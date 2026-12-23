using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    private static async Task<Guid> ActivateWorkshop(WorkspaceApiHost host, JsonNode live)
    {
        using var creator = host.As("walkthrough-bootstrap", "workspace-creators");
        var staged = await Write(creator, HttpMethod.Post, "/api/workspaces", live, HttpStatusCode.Created);
        var workspace = staged.GetProperty("workspaceId").GetGuid();
        host.Bind(workspace, "booking", "calendar");
        await Write(creator, HttpMethod.Post, ProposalPath(workspace, staged.GetProperty("proposalId").GetGuid()) + "/apply",
            new { }, HttpStatusCode.OK);
        return workspace;
    }

    [Fact]
    public async Task WorkshopEditorsCanChangeDraftsWhileReceiversCanOnlyRead()
    {
        await using var host = fixture.OpenHost(false);
        var live = Example("workshop-reservations");
        var workspace = await ActivateWorkshop(host, live);
        using var editor = host.As("editor", "editors");
        var id = await CreateDocument(editor, workspace, "reservation", new { requester = "admin", purpose = "Install" });
        var document = DocumentUrl(workspace, id);
        var update = new { fields = new { purpose = "Install vise" } };
        await Write(editor, HttpMethod.Patch, document, update, HttpStatusCode.OK);
        await Error(await editor.GetAsync(DefinitionUrl(workspace)), HttpStatusCode.Forbidden);
        await Error(await editor.PostAsJsonAsync(ProposalCollection(workspace), live), HttpStatusCode.Forbidden);

        foreach (var subject in new[] { "workshop-booking", "workshop-calendar" })
        {
            using var service = host.As(subject);
            var revision = await service.GetFromJsonAsync<JsonElement>(document + "/revisions/2");
            Assert.Equal("Install vise", String(revision.GetProperty("fields"), "purpose"));
            await Error(await service.PatchAsJsonAsync(document, new { fields = new { purpose = "Changed" } }),
                HttpStatusCode.Forbidden);
            await Error(await service.GetAsync(DefinitionUrl(workspace)), HttpStatusCode.Forbidden);
        }

        using var inventory = host.As("inventory-service");
        await Error(await inventory.GetAsync(document), HttpStatusCode.Forbidden);
        using var unmapped = host.As("admin");
        await Error(await unmapped.GetAsync(DefinitionUrl(workspace)), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task WorkshopDataAdministratorCanCopyBothEquipmentNames()
    {
        await using var host = fixture.OpenHost(false);
        var live = Example("workshop-reservations");
        var workspace = await ActivateWorkshop(host, live);
        using var admin = host.As("admin", "admins");
        using var reader = host.As("reader", "readers");
        var first = await CreateDocument(admin, workspace, "equipment", new { name = "Drill A", assetTag = "DR-01" });
        var second = await CreateDocument(admin, workspace, "equipment", new { name = "Drill B", assetTag = "DR-02" });
        live["documentTypes"]!["equipment"]!["fields"]!["newque"] = JsonNode.Parse("""{"type":"text","label":"newque","required":true}""");
        var proposal = ProposalPath(workspace, await StageMigration(admin, workspace, live));
        using var rule = await admin.PutReviewedAsync(proposal + "/backfills", new { typeId = "equipment", fieldId = "newque", sourceFieldId = "name" });
        rule.EnsureSuccessStatusCode();
        var preview = await admin.GetFromJsonAsync<JsonElement>(proposal);
        Assert.True(preview.GetProperty("ready").GetBoolean());
        Assert.True(preview.GetProperty("canApply").GetBoolean());
        Assert.Equal(new[] { "Drill A", "Drill B" }, Diagnostics(preview).Select(d => String(d, "proposedValue")).Order());
        await Write(admin, HttpMethod.Post, proposal + "/apply", new { }, HttpStatusCode.OK);
        foreach (var (id, name) in new[] { (first, "Drill A"), (second, "Drill B") })
        {
            var document = DocumentUrl(workspace, id);
            Assert.Equal(name, String((await admin.GetFromJsonAsync<JsonElement>(document)).GetProperty("fields"), "newque"));
            Assert.Equal(name, String((await reader.GetFromJsonAsync<JsonElement>(document)).GetProperty("fields"), "newque"));
            await Error(await reader.PatchAsJsonAsync(document, new { fields = new { newque = "Edit" } }), HttpStatusCode.Forbidden);
        }
    }

    [Fact]
    public async Task DataAdministratorCanRepairRestrictedDataAndApplyTheReviewedCopy()
    {
        await using var host = fixture.OpenHost(false);
        var live = Example("issue-tracker");
        live["roles"]!["steward"] = JsonNode.Parse("""
            {"workspaceActions":["readDefinition","editDefinition","applyMigration","administerData"]}
            """);
        var issue = live["documentTypes"]!["issue"]!;
        issue["actionStates"] = JsonNode.Parse("""{"read":["inReview"],"edit":["inReview"],"readHistory":["inReview"]}""");
        var fields = issue["fields"]!;
        var restricted = JsonNode.Parse("""
            {"type":"text","label":"Original","readRoles":["editor"],"editRoles":["editor"],
             "readStates":["inReview"],"editStates":["inReview"],"editWhen":"assigned"}
            """)!;
        fields["original"] = restricted;
        fields["replacement"] = restricted.DeepClone();
        issue["searchFields"] = new JsonArray("original");
        live["views"]!["openIssues"]!["columns"] = new JsonArray("original");
        live["views"]!["openIssues"]!["sort"]!["field"] = "original";
        var workspace = await Activate(host, live);
        var neighbor = await Activate(host, live);
        using var owner = host.As("owner", "issue-admins");
        using var editor = host.As("editor", "issue-editors");
        using var steward = host.As("data-steward");
        var id = await CreateIssue(editor, workspace, "Needs repair");
        var document = DocumentUrl(workspace, id);
        var other = DocumentUrl(neighbor, await CreateIssue(editor, neighbor, "Other workspace"));
        var assignments = $"/api/workspaces/{workspace}/role-assignments";
        var grant = Binding("data-steward", "steward");
        await Error(await steward.PutAsJsonAsync(assignments, grant), HttpStatusCode.Forbidden);
        await GrantRole(owner, assignments, grant);
        await Error(await steward.GetAsync(other), HttpStatusCode.Forbidden);
        await Error(await owner.GetAsync(document), HttpStatusCode.Forbidden);

        var capabilities = (await steward.GetFromJsonAsync<JsonElement>(document)).GetProperty("capabilities");
        Assert.Contains("original", capabilities.GetProperty("editableFields").EnumerateArray().Select(e => e.GetString()));
        Assert.True(capabilities.GetProperty("canReadHistory").GetBoolean());
        Assert.False(capabilities.GetProperty("canArchive").GetBoolean());
        Assert.Empty(capabilities.GetProperty("transitions").EnumerateObject());
        await Write(steward, HttpMethod.Patch, document, new { fields = new { original = "Drill A" } }, HttpStatusCode.OK);
        Assert.Equal("Drill A", String((await steward.GetFromJsonAsync<JsonElement>(document)).GetProperty("fields"), "original"));
        Assert.Equal("Drill A", String((await steward.GetFromJsonAsync<JsonElement>(document + "/revisions/2")).GetProperty("fields"), "original"));
        await AssertViewPage(steward, $"/api/workspaces/{workspace}/search?text=Drill", 1, [id]);
        var rows = await AssertViewPage(steward, $"/api/workspaces/{workspace}/views/run?viewId=openIssues", 1, [id]);
        Assert.Equal("Drill A", String(Assert.Single(rows).GetProperty("fields"), "original"));

        fields["replacement"]!["required"] = true;
        var proposal = ProposalPath(workspace, await StageMigration(steward, workspace, live));
        using var saved = await steward.PutReviewedAsync(proposal + "/backfills",
            new { typeId = "issue", fieldId = "replacement", sourceFieldId = "original" });
        saved.EnsureSuccessStatusCode();
        var preview = await steward.GetFromJsonAsync<JsonElement>(proposal);
        Assert.True(preview.GetProperty("ready").GetBoolean());
        Assert.Equal("Drill A", String(Assert.Single(Diagnostics(preview)), "proposedValue"));
        using var revoked = await Send(owner, HttpMethod.Delete, assignments, grant);
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        await Error(await steward.GetAsync(document), HttpStatusCode.Forbidden);
        await Error(await steward.GetAsync(proposal), HttpStatusCode.Forbidden);
        await Error(await steward.ApplyReviewedAsync(proposal, revision: preview.GetProperty("revision").GetString()),
            HttpStatusCode.Forbidden);
        await GrantRole(owner, assignments, grant);
        await Write(steward, HttpMethod.Post, proposal + "/apply", new { }, HttpStatusCode.OK);
        var migrated = await steward.GetFromJsonAsync<JsonElement>(document);
        Assert.Equal("Drill A", String(migrated.GetProperty("fields"), "replacement"));
        Assert.Equal(3, Revision(migrated));
    }

    [Fact]
    public async Task ProposedDataAdministrationTakesEffectOnlyAfterItsOwnActivation()
    {
        await using var host = fixture.OpenHost(false);
        var live = Example("issue-tracker");
        var workspace = await Activate(host, live);
        using var operatorClient = host.As("operator", "issue-admins");
        using var editor = host.As("writer", "issue-editors");
        var doc = DocumentUrl(workspace, await CreateIssue(editor, workspace, "Source"));
        var roleChange = live.DeepClone();
        roleChange["roles"]!["admin"]!["workspaceActions"]!.AsArray().Add("administerData");
        var combined = roleChange.DeepClone();
        combined["documentTypes"]!["issue"]!["fields"]!["replacement"] =
            JsonNode.Parse("""{"type":"text","label":"Replacement","required":true,"readRoles":["editor"],"editRoles":["editor"]}""");
        var proposal = ProposalPath(workspace, await StageMigration(operatorClient, workspace, combined));
        using var save = await operatorClient.PutReviewedAsync(proposal + "/backfills",
            new { typeId = "issue", fieldId = "replacement", sourceFieldId = "title" });
        save.EnsureSuccessStatusCode();
        var blocked = await operatorClient.GetFromJsonAsync<JsonElement>(proposal);
        Assert.False(blocked.GetProperty("ready").GetBoolean());
        Assert.Empty(Diagnostics(blocked));
        await Error(await operatorClient.ApplyReviewedAsync(proposal), HttpStatusCode.Forbidden);
        var grant = ProposalPath(workspace, await StageMigration(operatorClient, workspace, roleChange));
        await Write(operatorClient, HttpMethod.Post, grant + "/apply", new { }, HttpStatusCode.OK);
        var ready = await operatorClient.GetFromJsonAsync<JsonElement>(proposal);
        Assert.True(ready.GetProperty("ready").GetBoolean());
        Assert.Equal("Source", String(Assert.Single(Diagnostics(ready)), "proposedValue"));
        await Write(operatorClient, HttpMethod.Post, proposal + "/apply", new { }, HttpStatusCode.OK);
        Assert.Equal("Source", String((await operatorClient.GetFromJsonAsync<JsonElement>(doc)).GetProperty("fields"), "replacement"));
    }
}
