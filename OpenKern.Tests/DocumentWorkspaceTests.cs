using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenKern.Client.Components.DocumentsAndRelationships.Documents.DataAccess;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task DocumentWorkspaceDiscoversFirstCreateWithoutDefinitionOrRecordRead()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        definition["views"] = new JsonObject();
        definition["roles"]!["intake"] = JsonNode.Parse("""{"documents":{"issue":{"actions":["create"]}}}""");
        definition["claimMappings"]!.AsArray()
            .Add(JsonNode.Parse("""{"claim":"sub","value":"intake","role":"intake"}"""));
        definition["documentTypes"]!["issue"]!["fields"]!["project"]!["editWhen"] = "assigned";
        var workspace = await Activate(host, definition);
        using var intake = host.As("intake");
        var root = $"/api/workspaces/{workspace}/documents";
        var type = Assert.Single((await intake.GetFromJsonAsync<DocumentTypeEntry[]>(root + "/types"))!);
        Assert.Equal("issue", type.TypeId);
        Assert.True(type.CanCreate);
        Assert.False(type.CanBrowse);
        await Error(await intake.GetAsync(root + "?typeId=issue"), HttpStatusCode.Forbidden);
        await Error(await intake.GetAsync($"/api/workspaces/{workspace}/definition"), HttpStatusCode.Forbidden);

        async Task<DocumentCreateForm> Form(HttpClient client, object fields)
        {
            using var response = await client.PostAsJsonAsync(root + "/create-form", new { typeId = "issue", fields });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<DocumentCreateForm>())!;
        }

        var blank = await Form(intake, new { });
        Assert.Equal("To Do", blank.InitialStateLabel);
        Assert.True(blank.Fields.Single(f => f.FieldId == "title").Required);
        Assert.DoesNotContain(blank.Fields, f => f.FieldId == "resolution");
        Assert.DoesNotContain("project", blank.EditableFields);
        Assert.Contains("project", (await Form(intake, new { assignee = "intake" })).EditableFields);
        var receipt = await Write(intake, HttpMethod.Post, root,
            new { typeId = "issue", fields = new { title = "Intake" } }, HttpStatusCode.Created);
        await Error(await intake.GetAsync(root + "/" + receipt.GetProperty("documentId").GetGuid()),
            HttpStatusCode.Forbidden);

        using var reviewer = host.As("reviewer", "issue-reviewers");
        Assert.Empty((await reviewer.GetFromJsonAsync<DocumentTypeEntry[]>(root + "/types"))!);
        using var assignee = host.As("reader", "issue-assignees");
        var rows = await assignee.GetFromJsonAsync<DocumentCollection>(root + "?typeId=issue");
        Assert.Equal(0, rows!.Total);
        await Error(await assignee.GetAsync(root + "?typeId=project"), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task DocumentWorkspaceLimitsTypePagesAndReferenceLabelsToCurrentReadGrants()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        definition["roles"]!["admin"]!["workspaceActions"]!.AsArray().Add("manageDocumentGrants");
        var workspace = await Activate(host, definition);
        using var editor = host.As("admin", "issue-admins", "issue-editors");
        using var reader = host.As("guest");
        var project = await CreateDocument(editor, workspace, "project", new { name = "Hidden project" });
        var issue = await CreateDocument(editor, workspace, "issue", new { title = "Shared issue", project });
        var privateIssue = await CreateIssue(editor, workspace, "Private issue");
        await GrantIncomingRead(editor, workspace, issue, "guest");
        var root = $"/api/workspaces/{workspace}/documents";
        Assert.Equal("issue",
            Assert.Single((await reader.GetFromJsonAsync<DocumentTypeEntry[]>(root + "/types"))!).TypeId);
        var page = await reader.GetFromJsonAsync<DocumentCollection>(root + "?typeId=issue&limit=1");
        Assert.Equal(1, page!.Total);
        Assert.Equal(issue, Assert.Single(page.Items).DocumentId);
        await Error(await reader.GetAsync(root + "?typeId=project"), HttpStatusCode.Forbidden);
        var read = await reader.GetFromJsonAsync<DocumentView>(DocumentUrl(workspace, issue));
        Assert.False(read!.Fields.TryGetProperty("project", out _));
        Assert.DoesNotContain(project, read.ReferenceLabels!.Keys);
        await GrantIncomingRead(editor, workspace, project, "guest");
        read = await reader.GetFromJsonAsync<DocumentView>(DocumentUrl(workspace, issue));
        Assert.Equal("Hidden project", read!.ReferenceLabels![project]);
        var archived = await Write(editor, HttpMethod.Post, DocumentUrl(workspace, issue) + "/archive",
            new { expectedRevision = 1 }, HttpStatusCode.OK);
        Assert.Equal(2, Revision(archived));
        await Write(editor, HttpMethod.Post, DocumentUrl(workspace, privateIssue) + "/archive", new { },
            HttpStatusCode.OK);
        await Write(editor, HttpMethod.Post, DocumentUrl(workspace, project) + "/archive", new { }, HttpStatusCode.OK);
        var all = await reader.GetFromJsonAsync<ArchivePage>(root + "/archive?limit=1");
        Assert.Equal(2, all!.Total);
        var second = await reader.GetFromJsonAsync<ArchivePage>(root + "/archive?limit=1&offset=1");
        Assert.Equal(new[] { issue, project }.Order(),
            all.Items.Concat(second!.Items).Select(i => i.DocumentId).Order());
        var mine = await reader.GetFromJsonAsync<ArchivePage>(root + "/archive?typeId=issue");
        Assert.Equal(1, mine!.Total);
        Assert.Equal("Shared issue", Assert.Single(mine.Items).Label);
        Assert.False((await reader.GetFromJsonAsync<DocumentView>(DocumentUrl(workspace, issue)))!.Capabilities!
            .CanRestore);
        await Error(await reader.GetAsync(root + "/archive?limit=0"), HttpStatusCode.BadRequest);
        page = await reader.GetFromJsonAsync<DocumentCollection>(root + "?typeId=issue");
        Assert.Equal(0, page!.Total);
    }

    [Fact]
    public async Task DocumentWorkspaceOpensInventoryReferencesAndReplaysExactClientWrites()
    {
        await using var host = fixture.OpenHost(false);
        var workspace = await Activate(host, Example("inventory"));
        using var counter = host.As("counter", "inventory-counters");
        counter.BaseAddress = new Uri(counter.BaseAddress!, "api/");
        var client = new DocumentWorkspaceClient(counter);
        var ct = CancellationToken.None;

        async Task<DocumentView> Create(string type, object values)
        {
            var fields = JsonSerializer.SerializeToElement(values);
            var key = Guid.NewGuid();
            var receipt = await client.SaveAsync(workspace, type, null, fields, key, ct);
            Assert.Equal(receipt, await client.SaveAsync(workspace, type, null, fields, key, ct));
            return await client.OpenAsync(workspace, receipt.DocumentId, ct);
        }

        var warehouse = await Create("warehouse", new { name = "West" });
        var product = await Create("product", new { name = "Packing tape" });
        var stock = await Create("stock",
            new { warehouse = warehouse.DocumentId, product = product.DocumentId, quantity = 0 });
        Assert.Equal("West", Assert.Single((await client.ListAsync(workspace, "warehouse", 0, [], ct)).Items).Label);
        Assert.Equal("Packing tape", stock.ReferenceLabels![product.DocumentId]);
        Assert.Empty(stock.Capabilities!.EditableFields);
        var stocktake = await Create("stocktake", new { stock = stock.DocumentId });
        var patch = JsonSerializer.SerializeToElement(new { count = 2.125m });
        var key = Guid.NewGuid();
        var saved = await client.SaveAsync(workspace, "stocktake", stocktake, patch, key, ct);
        Assert.Equal(2, saved.Revision);
        Assert.Equal(saved, await client.SaveAsync(workspace, "stocktake", stocktake, patch, key, ct));
        var stale = await Assert.ThrowsAsync<DocumentRequestException>(() =>
            client.SaveAsync(workspace, "stocktake", stocktake, patch, Guid.NewGuid(), ct));
        Assert.Equal("stale_revision", stale.Code);
        var current = await client.OpenAsync(workspace, saved.DocumentId, ct);
        Assert.Equal(2.125m, current.Fields.GetProperty("count").GetDecimal());
        Assert.Equal(stock.DocumentId, current.Fields.GetProperty("stock").GetGuid());
    }
}