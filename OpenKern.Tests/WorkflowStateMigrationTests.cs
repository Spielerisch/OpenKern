using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenKern.Client.Components.WorkspacesAndDefinitions.DefinitionProposals.DataAccess;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task HistoricalStatePoliciesProtectArchivesDuringPreviewAndActivation()
    {
        await using var host = fixture.OpenHost(false);
        var original = Example("issue-tracker");
        original["roles"]!["deleter"]!["documents"]!["issue"] = JsonNode.Parse("""{"actions":["deleteArchived"]}""");
        var workspace = await Activate(host, original);
        using var owner = host.As("steward", "issue-admins", "issue-editors");
        using var config = host.As("config", "issue-admins");
        using var restorer = host.As("records", "issue-restorers");
        using var custodian = host.As("custodian", "issue-redactors", "issue-deleters");
        var candidate = RenameReview(original);
        var type = candidate["documentTypes"]!["issue"]!;
        string[] actions = ["read", "readHistory", "restore", "redactArchived", "deleteArchived"];
        var limits = new JsonObject();
        foreach (var action in actions) limits[action] = new JsonArray("awaitingApproval");
        type["actionStates"] = limits;
        var path = ProposalPath(workspace, await StageMigration(owner, workspace, candidate));
        Assert.True((await owner.GetFromJsonAsync<JsonElement>(path)).GetProperty("ready").GetBoolean());

        var id = await IssueInReview(owner, workspace);
        var url = DocumentUrl(workspace, id);
        await Write(owner, HttpMethod.Post, url + "/archive", new { expectedRevision = 3 }, HttpStatusCode.OK);
        var hidden = await config.GetFromJsonAsync<JsonElement>(path);
        Assert.False(hidden.GetProperty("ready").GetBoolean());
        Assert.Empty(Diagnostics(hidden));
        Assert.DoesNotContain(id.ToString(), (await BlockedProblem(config, path)).GetRawText());
        var blocked = Assert.Single(Diagnostics(await owner.GetFromJsonAsync<JsonElement>(path)));
        Assert.Equal("archive_state_restricted", String(blocked, "code"));
        Assert.Equal(id, blocked.GetProperty("documentId").GetGuid());
        Assert.Equal("inReview", String(blocked, "fromState"));
        Assert.All(actions, action => Assert.Contains(action, String(blocked, "message")));

        var second = DocumentUrl(workspace, await IssueInReview(owner, workspace));
        await Write(owner, HttpMethod.Post, second + "/archive", new { }, HttpStatusCode.OK);
        type["historicalStates"] = new JsonArray("inReview");
        foreach (var action in actions) limits[action]!.AsArray().Add("inReview");
        using var saved = await owner.PutReviewedAsync(path, candidate);
        saved.EnsureSuccessStatusCode();
        Assert.True((await owner.GetFromJsonAsync<JsonElement>(path)).GetProperty("ready").GetBoolean());
        await Write(owner, HttpMethod.Post, path + "/apply", new { }, HttpStatusCode.OK);
        var archive = await restorer.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal("inReview", String(archive, "state"));
        Assert.Equal(4, Revision(archive));
        Assert.Equal(4, (await restorer.GetFromJsonAsync<JsonElement>(url + "/history")).GetArrayLength());
        await Error(await restorer.PostAsJsonAsync(url + "/restore", new { state = "inReview" }),
            HttpStatusCode.UnprocessableEntity, "invalid_restore_state");
        await Error(await owner.PostAsJsonAsync(url + "/restore", new { state = "awaitingApproval" }),
            HttpStatusCode.Forbidden);
        await Write(restorer, HttpMethod.Post, url + "/restore", new { state = "awaitingApproval" }, HttpStatusCode.OK);
        Assert.Equal("awaitingApproval", String(await restorer.GetFromJsonAsync<JsonElement>(url), "state"));
        await Write(custodian, HttpMethod.Post, second + "/redact", new { fieldId = "title" }, HttpStatusCode.OK);
        await Write(custodian, HttpMethod.Post, second + "/delete", new { expectedRevision = 5 }, HttpStatusCode.OK);
    }

    [Fact]
    public async Task HistoricalStateReadWarningsRespectCurrentRecordAndFieldPermissions()
    {
        await using var host = fixture.OpenHost(false);
        var original = Example("issue-tracker");
        original["roles"]!["restorer"]!["documents"]!["issue"] = JsonNode.Parse("""
            {"actions":["restore"],"readWhen":[{"states":["inReview"]}]}
            """);
        original["documentTypes"]!["issue"]!["fields"]!["notes"] = JsonNode.Parse("""
            {"type":"text","label":"Notes","readRoles":["editor"],"readStates":["inReview"]}
            """);
        var workspace = await Activate(host, original);
        using var owner = host.As("steward", "issue-admins", "issue-editors");
        using var config = host.As("config", "issue-admins");
        using var restorer = host.As("records", "issue-restorers", "issue-reviewers");
        var url = DocumentUrl(workspace, await IssueInReview(owner, workspace));
        await Write(owner, HttpMethod.Post, url + "/archive", new { }, HttpStatusCode.OK);
        var candidate = RenameReview(original);
        var permissions = candidate["roles"]!["restorer"]!["documents"]!["issue"]!["readWhen"]![0]!;
        var type = candidate["documentTypes"]!["issue"]!;
        var field = type["fields"]!["notes"]!;
        permissions["states"] = new JsonArray("awaitingApproval");
        field["readStates"] = new JsonArray("awaitingApproval");
        var path = ProposalPath(workspace, await StageMigration(owner, workspace, candidate));
        var preview = await owner.GetFromJsonAsync<JsonElement>(path);
        Assert.True(preview.GetProperty("ready").GetBoolean());
        var warnings = Diagnostics(preview);
        Assert.Equal(2, warnings.Length);
        Assert.All(warnings, row => Assert.Equal("archive_read_changed", String(row, "code")));
        Assert.Contains(warnings, row => row.GetProperty("field").GetString() == "notes");
        var limited = Assert.Single(Diagnostics(await restorer.GetFromJsonAsync<JsonElement>(path)));
        Assert.Contains("restorer", String(limited, "message"));
        Assert.DoesNotContain("notes", limited.GetRawText());
        Assert.Empty(Diagnostics(await config.GetFromJsonAsync<JsonElement>(path)));

        type["historicalStates"] = new JsonArray("inReview");
        permissions["states"]!.AsArray().Add("inReview");
        field["readStates"]!.AsArray().Add("inReview");
        using var saved = await owner.PutReviewedAsync(path, candidate);
        saved.EnsureSuccessStatusCode();
        Assert.Empty(Diagnostics(await owner.GetFromJsonAsync<JsonElement>(path)));
        await Write(owner, HttpMethod.Post, path + "/apply", new { }, HttpStatusCode.OK);
        using var form = await restorer.GetAsync(url + "/restore-form");
        form.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task FirstWorkflowValidatesBackfillReferencesInTheNewInitialState()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("inventory");
        var workspace = await Activate(host, definition);
        using var owner = host.As("operator", "inventory-admins", "inventory-counters", "inventory-services");
        var warehouse = await CreateDocument(owner, workspace, "warehouse", new { name = "West" });
        var product = await CreateDocument(owner, workspace, "product", new { name = "Pencil" });
        var stock = await CreateDocument(owner, workspace, "stock", new { warehouse, product, quantity = 12 });
        var types = definition["documentTypes"]!;
        types["warehouse"]!["workflow"] = JsonNode.Parse("""
            {"initialState":"open","states":{"open":"Open","closed":"Closed"},"transitions":{}}
            """);
        types["stock"]!["fields"]!["backup"] = JsonNode.Parse("""
            {"label":"Backup warehouse","type":"reference","targetType":"warehouse","required":true}
            """);
        foreach (var allowed in new[] { "closed", "open" })
        {
            types["stock"]!["fields"]!["backup"]!["eligibleStates"] = new JsonArray(allowed);
            var path = ProposalPath(workspace, await StageMigration(owner, workspace, definition));
            using var mapping = await owner.PutReviewedAsync(path + "/mappings",
                new { mappings = new[] { new StateMapping("warehouse", null, "open") } });
            mapping.EnsureSuccessStatusCode();
            using var saved = await owner.PutReviewedAsync(path + "/backfills",
                new { typeId = "stock", fieldId = "backup", value = warehouse });
            saved.EnsureSuccessStatusCode();
            if (allowed == "closed")
                Assert.Contains(Diagnostics(await BlockedProblem(owner, path)), d => String(d, "code") == "invalid_reference");
            else
                await Write(owner, HttpMethod.Post, path + "/apply", new { }, HttpStatusCode.OK);
        }
        var record = await owner.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, stock));
        Assert.Equal(warehouse, record.GetProperty("fields").GetProperty("backup").GetGuid());
    }

    [Fact]
    public async Task FirstWorkflowRequiresAnExplicitNullMappingAndKeepsHistoricalRevisions()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("inventory");
        var grants = definition["roles"]!["counter"]!["documents"]!["stock"]!["actions"]!.AsArray();
        grants.Add("readHistory");
        grants.Add("archive");
        grants.Add("restore");
        var workspace = await Activate(host, definition);
        using var owner = host.As("operator", "inventory-admins", "inventory-counters");
        var warehouse = await CreateDocument(owner, workspace, "warehouse", new { name = "West" });
        async Task<string> Stock(string name)
        {
            var product = await CreateDocument(owner, workspace, "product", new { name });
            return DocumentUrl(workspace, await CreateDocument(owner, workspace, "stock",
                new { warehouse, product, quantity = 12 }));
        }
        var active = await Stock("Pencil");
        var original = await owner.GetFromJsonAsync<JsonElement>(active + "/revisions/1");
        var archived = await Stock("Paper");
        await Write(owner, HttpMethod.Post, archived + "/archive", new { }, HttpStatusCode.OK);
        var type = definition["documentTypes"]!["stock"]!;
        type["historicalStates"] = new JsonArray("legacy");
        type["actionStates"] = JsonNode.Parse("""{"restore":["legacy"]}""");
        var blocked = ProposalPath(workspace, await StageMigration(owner, workspace, definition));
        Assert.Equal("archive_state_restricted", String(Assert.Single(Diagnostics(await BlockedProblem(owner, blocked))), "code"));
        type.AsObject().Remove("historicalStates");
        type["workflow"] = JsonNode.Parse("""
            {"initialState":"available","states":{"held":"Held","available":"Available"},"transitions":{}}
            """);
        type["actionStates"] = JsonNode.Parse("""{"restore":["available"]}""");
        var id = await StageMigration(owner, workspace, definition);
        var path = ProposalPath(workspace, id);
        var preview = await owner.GetFromJsonAsync<JsonElement>(path);
        Assert.False(preview.GetProperty("ready").GetBoolean());
        Assert.Contains(Diagnostics(preview), d => String(d, "code") == "archive_state_restricted");
        type.AsObject().Remove("actionStates");
        using var saved = await owner.PutReviewedAsync(path, definition);
        saved.EnsureSuccessStatusCode();
        var missing = Assert.Single(Diagnostics(await BlockedProblem(owner, path)));
        Assert.Equal("state_mapping_required", String(missing, "code"));
        Assert.Equal(JsonValueKind.Null, missing.GetProperty("fromState").ValueKind);
        var mapping = new StateMapping("stock", null, "available");
        foreach (var invalid in new object[][]
                 {
                     [new { typeId = "stock", to = "available" }], [mapping with { From = "" }],
                     [mapping with { To = "held" }], [mapping, mapping], [new StateMapping("stocktake", null, "draft")]
                 })
            await Error(await owner.PutReviewedAsync(path + "/mappings", new { mappings = invalid }),
                HttpStatusCode.UnprocessableEntity, "invalid_mappings");

        using var api = host.As("operator", "inventory-admins", "inventory-counters");
        api.BaseAddress = new Uri(api.BaseAddress!, "api/");
        var client = new InitialProposalClient(api);
        await client.MappingsAsync(workspace, await client.PreviewAsync(workspace, id, default), [mapping], default);
        var ready = await client.PreviewAsync(workspace, id, default);
        Assert.True(ready.Ready);
        Assert.Equal(mapping, Assert.Single(ready.Mappings));
        var mapped = Assert.Single(ready.Diagnostics);
        Assert.Equal("state_mapped", mapped.Code);
        Assert.Null(mapped.FromState);
        Assert.Equal("available", mapped.ToState);
        var late = await Stock("Pen");
        await client.ApplyAsync(workspace, ready, default);
        foreach (var row in new[] { active, late })
        {
            var history = await owner.GetFromJsonAsync<JsonElement>(row + "/history");
            Assert.Equal(2, history.GetArrayLength());
            Assert.Equal("migration", String(history[1], "action"));
            Assert.Equal("operator", String(history[1], "actorSubject"));
            Assert.Equal(JsonValueKind.Null, history[1].GetProperty("fromState").ValueKind);
            Assert.Equal("available", String(history[1], "toState"));
            Assert.True(JsonElement.DeepEquals(history[0].GetProperty("fields"), history[1].GetProperty("fields")));
        }
        Assert.True(JsonElement.DeepEquals(original, await owner.GetFromJsonAsync<JsonElement>(active + "/revisions/1")));
        var archive = await owner.GetFromJsonAsync<JsonElement>(archived);
        Assert.Equal(2, Revision(archive));
        Assert.Equal(JsonValueKind.Null, archive.GetProperty("state").ValueKind);
        await Write(owner, HttpMethod.Post, archived + "/restore", new { state = "available" }, HttpStatusCode.OK);
    }
}
