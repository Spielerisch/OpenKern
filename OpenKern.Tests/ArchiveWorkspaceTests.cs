using System.Net;
using System.Net.Http.Json;
using OpenKern.Client.Components.DocumentsAndRelationships.Documents.DataAccess;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Relationships.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task WorkspaceStockArchiveReplaysAndRestoresWithoutChangingPriorMoveHistory()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("inventory");
        var actions = definition["roles"]!["receiver"]!["documents"]!["stock"]!["actions"]!.AsArray();
        actions.Add("readHistory");
        actions.Add("archive");
        actions.Add("restore");
        var workspace = await Activate(host, definition);
        using var counter = host.As("counter", "inventory-counters");
        using var editor = host.As("maya", "inventory-counters", "inventory-services");
        editor.BaseAddress = new Uri(editor.BaseAddress!, "api/");
        var client = new DocumentWorkspaceClient(editor);
        var ct = CancellationToken.None;
        var west = await CreateDocument(counter, workspace, "warehouse", new { name = "West" });
        var east = await CreateDocument(counter, workspace, "warehouse", new { name = "East" });
        var product = await CreateDocument(counter, workspace, "product", new { name = "Cartons" });
        var stock = await CreateDocument(counter, workspace, "stock",
            new { warehouse = west, product, quantity = 2.125m });
        var root = DocumentUrl(workspace, stock);
        await client.MoveAsync(workspace, west, new MoveReferenceRequest("stock", "warehouse", stock, east, 1),
            Guid.NewGuid(), ct);
        var page = await client.HistoryAsync(workspace, stock, null, null, ct);

        var original = await client.OpenAsync(workspace, stock, ct);
        Assert.True(original.Capabilities!.CanArchive);
        Assert.False(original.Capabilities.CanRestore);
        var archiveKey = Guid.NewGuid();
        var archived = await client.ArchiveAsync(workspace, stock, original.Revision, archiveKey, ct);
        Assert.Equal(archived, await client.ArchiveAsync(workspace, stock, original.Revision, archiveKey, ct));
        Assert.Empty((await client.ListAsync(workspace, "stock", 0, [], ct)).Items);
        var archive = await client.ArchivePageAsync(workspace, null, 0, ct);
        Assert.Equal(1, archive.Total);
        var archivedStock = Assert.Single(archive.Items);
        Assert.Equal(stock, archivedStock.DocumentId);
        Assert.Contains("Cartons", archivedStock.Label);
        Assert.Contains("East", archivedStock.Label);
        var archivedView = await client.OpenAsync(workspace, stock, ct);
        Assert.False(archivedView.Capabilities!.CanArchive);
        Assert.True(archivedView.Capabilities.CanRestore);
        Assert.False(archivedView.HasEditableFields);
        Assert.False((await counter.GetFromJsonAsync<DocumentView>(root))!.Capabilities!.CanRestore);
        await Error(await counter.GetAsync(root + "/restore-form"), HttpStatusCode.Forbidden);
        var form = await client.RestoreFormAsync(workspace, stock, null, ct);
        Assert.Empty(form.States);
        Assert.Equal(archived.Revision, form.Revision);
        var restoreKey = Guid.NewGuid();
        var restore = new RestoreDocument(null, default, form.Revision);
        var receipt = await client.RestoreAsync(workspace, stock, restore, restoreKey, ct);
        Assert.Equal(receipt, await client.RestoreAsync(workspace, stock, restore, restoreKey, ct));
        Assert.Equal(stock, Assert.Single((await client.ListAsync(workspace, "stock", 0, [], ct)).Items).DocumentId);
        Assert.Empty((await client.ArchivePageAsync(workspace, "stock", 0, ct)).Items);
        var after = await client.HistoryAsync(workspace, stock, null, null, ct);
        Assert.Equal(new[] { "restore", "archive" }, after.Revisions.Take(2).Select(r => r.Action));
        Assert.Equal(page.Revisions.Select(r => (r.Revision, r.ActorSubject, r.At, r.Fields.GetRawText())),
            after.Revisions.Skip(2).Select(r => (r.Revision, r.ActorSubject, r.At, r.Fields.GetRawText())));
        var move = after.Revisions.Single(r => r.Revision == 2);
        Assert.Equal("maya", move.ActorSubject);
        Assert.Equal(west, move.Changes["warehouse"].OldValue!.Value.GetGuid());
        Assert.Equal(east, move.Changes["warehouse"].NewValue!.Value.GetGuid());
    }
}