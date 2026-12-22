using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using OpenKern.Client.Components.DocumentsAndRelationships.Documents.DataAccess;
using OpenKern.Components.DocumentsAndRelationships.DocumentHistory.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Relationships.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RevisionHistoryWorkspaceProjectsOnlyReadableMoveEndpoints(bool showRestricted)
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        definition["documentTypes"]!["issue"]!["fields"]!["project"]!["showRestrictedIds"] = showRestricted;
        definition["roles"]!["admin"]!["workspaceActions"]!.AsArray().Add("manageDocumentGrants");
        definition["roles"]!["auditor"] =
            JsonNode.Parse("""{"documents":{"issue":{"actions":["read","readHistory"]}}}""");
        definition["claimMappings"]!.AsArray()
            .Add(JsonNode.Parse("""{"claim":"sub","value":"auditor","role":"auditor"}"""));
        var workspace = await Activate(host, definition);
        using var editor = host.As("maya", "issue-admins", "issue-editors");
        using var auditor = host.As("auditor");
        using var assignee = host.As("lukas", "issue-assignees");
        var billing = await CreateDocument(editor, workspace, "project", new { name = "Billing" });
        var portal = await CreateDocument(editor, workspace, "project", new { name = "Portal" });
        var issue = await CreateDocument(editor, workspace, "issue",
            new { title = "Check tax", project = billing, assignee = "lukas" });
        var root = DocumentUrl(workspace, issue);
        var path = root + "/history/page";
        await GrantIncomingRead(editor, workspace, portal, "auditor");
        await Write(editor, HttpMethod.Post, DocumentUrl(workspace, billing) + "/incoming/move",
            new MoveReferenceRequest("issue", "project", issue, portal, 1), HttpStatusCode.OK, Guid.NewGuid());
        await Write(editor, HttpMethod.Patch, root, new { fields = new { resolution = "Private outcome" } },
            HttpStatusCode.OK);
        var full = await editor.GetFromJsonAsync<DocumentHistoryPage>(path + "?revision=2");
        Assert.Equal("Billing", full!.ReferenceLabels[billing]);
        Assert.Equal("Portal", full.ReferenceLabels[portal]);
        var committed = Assert.Single(full.Revisions);
        Assert.Equal("maya", committed.ActorSubject);
        Assert.Equal(WorkspaceApiHost.Issuer, committed.ActorIssuer);
        Assert.Equal(billing, committed.Changes["project"].OldValue!.Value.GetGuid());
        Assert.Equal(portal, committed.Changes["project"].NewValue!.Value.GetGuid());
        Assert.False(committed.Fields.TryGetProperty("resolution", out _));
        var audit = (await auditor.GetFromJsonAsync<DocumentHistoryPage>(path + "?limit=1"))!;
        Assert.DoesNotContain(billing, audit.ReferenceLabels.Keys);
        Assert.DoesNotContain("resolution", audit.FieldLabels.Keys);
        var latest = Assert.Single(audit.Revisions);
        if (showRestricted)
        {
            Assert.Equal(2, latest.Revision);
            Assert.Equal(billing, Assert.Single(latest.Changes["project"].OldRestrictedIds!));
            Assert.Equal("Portal", audit.ReferenceLabels[portal]);
            Assert.Equal(2, audit.NextBefore);
            var older =
                await auditor.GetFromJsonAsync<DocumentHistoryPage>(path + "?limit=1&before=" + audit.NextBefore);
            Assert.Equal(1, Assert.Single(older!.Revisions).Revision);
            Assert.Null(older.NextBefore);
        }
        else
        {
            Assert.Equal(1, latest.Revision);
            Assert.DoesNotContain("project", latest.Changes.Keys);
            Assert.Null(audit.NextBefore);
        }

        Assert.False((await assignee.GetFromJsonAsync<DocumentView>(root))!.Capabilities!.CanReadHistory);
        await Error(await assignee.GetAsync(path), HttpStatusCode.Forbidden);
        await Error(await assignee.GetAsync(path + "?revision=2"), HttpStatusCode.Forbidden);
        await Error(await editor.GetAsync(path + "?revision=12"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task RevisionHistoryWorkspaceShowsTheCommittedStockMoveAfterFurtherEdits()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("inventory");
        definition["roles"]!["receiver"]!["documents"]!["stock"]!["actions"]!.AsArray().Add("readHistory");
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
        var move = new MoveReferenceRequest("stock", "warehouse", stock, east, 1);
        var key = Guid.NewGuid();
        await client.MoveAsync(workspace, west, move, key, ct);
        await client.MoveAsync(workspace, west, move, key, ct);
        var root = DocumentUrl(workspace, stock);
        await Write(editor, HttpMethod.Patch, root, new { fields = new { quantity = 8 } }, HttpStatusCode.OK);
        var page = await client.HistoryAsync(workspace, stock, null, null, ct);
        Assert.Contains("Cartons", page.RecordLabel);
        Assert.Contains("East", page.RecordLabel);
        Assert.Equal(new long[] { 3, 2, 1 }, page.Revisions.Select(e => e.Revision));
        var snapshot = await client.HistoryAsync(workspace, stock, null, 2, ct);
        var entry = Assert.Single(snapshot.Revisions);
        Assert.Equal("maya", entry.ActorSubject);
        Assert.True(entry.At > DateTimeOffset.UnixEpoch);
        Assert.Equal(page.Revisions[1].At, entry.At);
        Assert.Equal(2.125m, entry.Fields.GetProperty("quantity").GetDecimal());
        Assert.Equal("West", snapshot.ReferenceLabels[entry.Changes["warehouse"].OldValue!.Value.GetGuid()]);
        Assert.Equal("East", snapshot.ReferenceLabels[entry.Changes["warehouse"].NewValue!.Value.GetGuid()]);
        await Error(await counter.GetAsync(root + "/history/page"), HttpStatusCode.Forbidden);
    }
}