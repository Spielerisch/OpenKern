using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task StockEnforcesTypedWorkspaceReferencesAndAtomicCompoundUniqueness()
    {
        await using var host = fixture.OpenHost();
        var workspace = await Activate(host, Example("inventory"));
        var secondWorkspace = await Activate(host, Example("inventory"));
        using var counter = host.As("counter", "inventory-counters");
        var path = DocumentsUrl(workspace);

        var west = await CreateDocument(counter, workspace, "warehouse", new { name = "West" });
        var pencil = await CreateDocument(counter, workspace, "product", new { name = "Pencil" });
        var otherWest = await CreateDocument(counter, secondWorkspace, "warehouse", new { name = "West" });
        var otherPencil = await CreateDocument(counter, secondWorkspace, "product", new { name = "Pencil" });

        static object Stock(Guid warehouse, Guid product, decimal quantity)
        {
            return new { typeId = "stock", fields = new { warehouse, product, quantity } };
        }

        await Error(await Send(counter, HttpMethod.Post, path, Stock(pencil, west, 1)),
            HttpStatusCode.UnprocessableEntity, "invalid_reference");
        await Error(await Send(counter, HttpMethod.Post, path, Stock(otherWest, pencil, 1)),
            HttpStatusCode.UnprocessableEntity, "invalid_reference");

        var creates = await Task.WhenAll(
            Send(counter, HttpMethod.Post, path, Stock(west, pencil, 4.5m)),
            Send(counter, HttpMethod.Post, path, new
            {
                typeId = "stock", fields = new
                {
                    warehouse = west.ToString("D").ToUpperInvariant(),
                    product = pencil.ToString("D").ToUpperInvariant(), quantity = 4.5m
                }
            }));
        using var committed = Assert.Single(creates, result => result.StatusCode == HttpStatusCode.Created);
        await Error(Assert.Single(creates, result => result.StatusCode == HttpStatusCode.Conflict),
            HttpStatusCode.Conflict, "unique_conflict");
        var created = await committed.Content.ReadFromJsonAsync<JsonElement>();
        var documentPath = DocumentUrl(workspace, created.GetProperty("documentId").GetGuid());
        var stock = await counter.GetFromJsonAsync<JsonElement>(documentPath);
        Assert.Equal(JsonValueKind.Null, stock.GetProperty("state").ValueKind);
        Assert.Equal(4.5m, stock.GetProperty("fields").GetProperty("quantity").GetDecimal());
        Assert.Equal(west, stock.GetProperty("fields").GetProperty("warehouse").GetGuid());

        using var receiver = host.As("stock-service", "inventory-services");
        // The portable grants intentionally differ from the disposable walkthrough.
        await Error(await counter.GetAsync(documentPath + "/revisions/1"), HttpStatusCode.Forbidden);
        await Error(await receiver.GetAsync(documentPath + "/revisions/1"), HttpStatusCode.Forbidden);
        var projection = (await receiver.GetFromJsonAsync<JsonElement>(documentPath)).GetProperty("fields");
        Assert.False(projection.TryGetProperty("warehouse", out _));
        Assert.False(projection.TryGetProperty("product", out _));
        await Write(receiver, HttpMethod.Patch, documentPath,
            new { expectedRevision = 1, fields = new { quantity = 5.5m } }, HttpStatusCode.OK);
        await Write(counter, HttpMethod.Post, DocumentsUrl(secondWorkspace), Stock(otherWest, otherPencil, 10m),
            HttpStatusCode.Created);
    }
}
