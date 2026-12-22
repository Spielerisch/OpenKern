using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task ArchiveScopeChangesPreserveStockAndEnforceUniqueReservationsOnRestore()
    {
        await using var host = fixture.OpenHost(false);
        var original = Example("inventory");
        var actions = original["roles"]!["counter"]!["documents"]!["stock"]!["actions"]!.AsArray();
        actions.Add("archive");
        actions.Add("restore");
        actions.Add("edit");
        var workspace = await Activate(host, original);
        using var operatorClient = host.As("mira", "inventory-admins", "inventory-counters");
        using var configOnly = host.As("reviewer", "inventory-admins");
        var west = await CreateDocument(operatorClient, workspace, "warehouse", new { name = "West" });
        var east = await CreateDocument(operatorClient, workspace, "warehouse", new { name = "East" });
        var pencil = await CreateDocument(operatorClient, workspace, "product", new { name = "Pencil" });
        var originalFields = new { warehouse = west, product = pencil, quantity = 12 };
        var id = await CreateDocument(operatorClient, workspace, "stock", originalFields);
        var url = DocumentUrl(workspace, id);
        await Write(operatorClient, HttpMethod.Post, url + "/archive", new { expectedRevision = 1 }, HttpStatusCode.OK);
        var snapshot = await operatorClient.GetFromJsonAsync<JsonElement>(url);

        var stock = new { typeId = "stock", fields = originalFields };
        await Error(await operatorClient.PostAsJsonAsync(DocumentsUrl(workspace), stock), HttpStatusCode.Conflict,
            "unique_conflict");

        var activeOnly = original.DeepClone();
        activeOnly["documentTypes"]!["stock"]!["uniqueActiveOnly"] = true;
        var relax = ProposalPath(workspace, await StageMigration(operatorClient, workspace, activeOnly));
        await Write(operatorClient, HttpMethod.Post, relax + "/apply", new { }, HttpStatusCode.OK);
        var duplicate = await CreateDocument(operatorClient, workspace, "stock", originalFields);
        var key = Guid.NewGuid();
        await Error(await Send(operatorClient, HttpMethod.Post, url + "/restore", new { expectedRevision = 2 }, key),
            HttpStatusCode.Conflict, "unique_conflict");
        Assert.True(JsonElement.DeepEquals(snapshot, await operatorClient.GetFromJsonAsync<JsonElement>(url)));

        // Returning to the original definition would reserve the same pair twice.
        // Reviewers must be able to read the conflicting records and reference values to see why.
        var restrict = ProposalPath(workspace, await StageMigration(operatorClient, workspace, original));
        var visible = await operatorClient.GetFromJsonAsync<JsonElement>(restrict);
        var collisions = Diagnostics(visible).Where(d => String(d, "code") == "unique_conflict");
        Assert.Equal(new[] { id, duplicate }.Order(),
            collisions.Select(d => d.GetProperty("documentId").GetGuid()).Order());
        var hidden = await configOnly.GetFromJsonAsync<JsonElement>(restrict);
        Assert.False(hidden.GetProperty("ready").GetBoolean());
        Assert.Empty(Diagnostics(hidden));
        var blocked = await BlockedProblem(configOnly, restrict);
        Assert.DoesNotContain(id.ToString(), blocked.GetRawText());
        Assert.DoesNotContain(duplicate.ToString(), blocked.GetRawText());

        // The failed restoration consumed neither the archive revision nor its request ID.
        await Write(operatorClient, HttpMethod.Post, url + "/restore",
            new { expectedRevision = 2, fields = new { warehouse = east } }, HttpStatusCode.OK, key);
        var restored = await operatorClient.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal(3, Revision(restored));
        Assert.Equal(east, restored.GetProperty("fields").GetProperty("warehouse").GetGuid());
        var second = DocumentUrl(workspace, duplicate);
        await Write(operatorClient, HttpMethod.Post, second + "/archive", new { expectedRevision = 1 },
            HttpStatusCode.OK);
        await Write(operatorClient, HttpMethod.Patch, url,
            new { expectedRevision = 3, fields = new { warehouse = west } }, HttpStatusCode.OK);
        await Write(operatorClient, HttpMethod.Post, second + "/restore",
            new { expectedRevision = 2, fields = new { warehouse = east } }, HttpStatusCode.OK);
        await Write(operatorClient, HttpMethod.Post, restrict + "/apply", new { }, HttpStatusCode.OK);
        await Write(operatorClient, HttpMethod.Post, url + "/archive", new { expectedRevision = 4 }, HttpStatusCode.OK);
        await Error(await operatorClient.PostAsJsonAsync(DocumentsUrl(workspace),
                new { typeId = "stock", fields = new { warehouse = west, product = pencil, quantity = 3 } }),
            HttpStatusCode.Conflict, "unique_conflict");
    }

    [Fact]
    public async Task ArchiveKeepsExistingReferencesAndRejectsNewLinksUntilRestore()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("inventory");
        var actions = definition["roles"]!["counter"]!["documents"]!["warehouse"]!["actions"]!.AsArray();
        actions.Add("archive");
        actions.Add("restore");
        var workspace = await Activate(host, definition);
        using var caller = host.As("counter", "inventory-counters", "inventory-services");
        var west = await CreateDocument(caller, workspace, "warehouse", new { name = "West" });
        var pen = await CreateDocument(caller, workspace, "product", new { name = "Pen" });
        var book = await CreateDocument(caller, workspace, "product", new { name = "Book" });
        var stock = await CreateDocument(caller, workspace, "stock",
            new { warehouse = west, product = pen, quantity = 10 });
        var warehouseUrl = DocumentUrl(workspace, west);
        var stockUrl = DocumentUrl(workspace, stock);
        await Write(caller, HttpMethod.Post, warehouseUrl + "/archive", new { expectedRevision = 1 },
            HttpStatusCode.OK);

        // Keeping an existing link while editing is allowed, including echoing the original reference.
        await Write(caller, HttpMethod.Patch, stockUrl, new { fields = new { warehouse = west, quantity = 11 } },
            HttpStatusCode.OK);
        Assert.Equal(west,
            (await caller.GetFromJsonAsync<JsonElement>(stockUrl)).GetProperty("fields").GetProperty("warehouse")
            .GetGuid());
        var newStock = new { typeId = "stock", fields = new { warehouse = west, product = book, quantity = 3 } };
        await Error(await caller.PostAsJsonAsync(DocumentsUrl(workspace), newStock), HttpStatusCode.UnprocessableEntity,
            "invalid_reference");

        await Write(caller, HttpMethod.Post, warehouseUrl + "/restore", new { expectedRevision = 2 },
            HttpStatusCode.OK);
        await Write(caller, HttpMethod.Post, DocumentsUrl(workspace), newStock, HttpStatusCode.Created);
    }
}