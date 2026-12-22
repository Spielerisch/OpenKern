using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task ExternalInventoryServiceReconcilesTheApprovedRevisionAfterRestart()
    {
        Guid workspace, stock, stocktake;
        await using (var setup = fixture.OpenHost(false))
        {
            workspace = await Activate(setup, Example("inventory"));
            using var counter = setup.As("counter", "inventory-counters");
            var warehouse = await CreateDocument(counter, workspace, "warehouse", new { name = "West" });
            var product = await CreateDocument(counter, workspace, "product", new { name = "Pencil" });
            stock = await CreateDocument(counter, workspace, "stock", new { warehouse, product, quantity = 12 });
            stocktake = await CreateDocument(counter, workspace, "stocktake", new { stock, count = 10 });
            var path = DocumentUrl(workspace, stocktake);
            await Transition(counter, path, "submit", 1);
            await Transition(counter, path, "approve", 2);
            var unchanged = await counter.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, stock));
            Assert.Equal(12m, unchanged.GetProperty("fields").GetProperty("quantity").GetDecimal());
            Assert.Equal(1, Revision(unchanged));
            await Write(counter, HttpMethod.Patch, path, new { expectedRevision = 3, fields = new { count = 9 } },
                HttpStatusCode.OK);
        }

        await using var receiver = await WorkflowReceiver.Start();
        var key = Guid.NewGuid();
        JsonElement committed;
        object adjustment;
        var stockPath = DocumentUrl(workspace, stock);
        await using (var worker = fixture.OpenHost())
        {
            worker.Services.GetRequiredService<IConfiguration>()
                    [$"Destinations:{workspace}:inventory-service:Endpoint"] =
                receiver.BaseAddress + "/notify";
            using var service = worker.As("reconciler", "inventory-services");
            var envelope = await receiver.NextNotification();
            Assert.Equal(stocktake, envelope.GetProperty("documentId").GetGuid());
            Assert.Equal(3, Revision(envelope));
            var approved = await service.GetFromJsonAsync<JsonElement>(
                DocumentUrl(workspace, stocktake) + "/revisions/" + Revision(envelope));
            Assert.Equal("approve", String(approved, "transactionId"));
            Assert.Equal(stock, approved.GetProperty("fields").GetProperty("stock").GetGuid());
            var counted = approved.GetProperty("fields").GetProperty("count").GetDecimal();
            Assert.Equal(10m, counted);

            var firstRead = await service.GetFromJsonAsync<JsonElement>(stockPath);
            Assert.Equal(-2m, counted - firstRead.GetProperty("fields").GetProperty("quantity").GetDecimal());
            using var concurrent = worker.As("warehouse-service", "inventory-services");
            await Write(concurrent, HttpMethod.Patch, stockPath,
                new { expectedRevision = 1, fields = new { quantity = 13 } }, HttpStatusCode.OK);
            await Error(await Send(service, HttpMethod.Patch, stockPath,
                    new { expectedRevision = Revision(firstRead), fields = new { quantity = counted } }, key),
                HttpStatusCode.Conflict, "stale_revision");

            var current = await service.GetFromJsonAsync<JsonElement>(stockPath);
            var onHand = current.GetProperty("fields").GetProperty("quantity").GetDecimal();
            var difference = counted - onHand;
            Assert.Equal(-3m, difference);
            adjustment = new { expectedRevision = Revision(current), fields = new { quantity = onHand + difference } };
            committed = await Write(service, HttpMethod.Patch, stockPath, adjustment, HttpStatusCode.OK, key);
            Assert.Equal(3, Revision(committed));
        }

        await using var restarted = fixture.OpenHost(false);
        using var sameService = restarted.As("reconciler", "inventory-services");
        var replay = await Write(sameService, HttpMethod.Patch, stockPath, adjustment, HttpStatusCode.OK, key);
        Assert.True(JsonElement.DeepEquals(committed, replay));
        var result = await sameService.GetFromJsonAsync<JsonElement>(stockPath);
        Assert.Equal(10m, result.GetProperty("fields").GetProperty("quantity").GetDecimal());
        Assert.Equal(3, Revision(result));
        await using var db = new NpgsqlConnection(fixture.ConnectionString);
        await db.OpenAsync();
        await using var count = new NpgsqlCommand("""
                                                  SELECT count(*) FROM document_history WHERE workspace_id=$1 AND document_id=$2 AND actor_subject='reconciler'
                                                  """, db);
        count.Parameters.AddWithValue(workspace);
        count.Parameters.AddWithValue(stock);
        Assert.Equal(1L, (long)(await count.ExecuteScalarAsync())!);
    }
}