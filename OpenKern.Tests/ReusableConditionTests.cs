using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    private static JsonNode ConditionalIssueDefinition()
    {
        var definition = Example("issue-tracker");
        var type = definition["documentTypes"]!["issue"]!;
        type["fields"]!["flagged"] = JsonNode.Parse("""{"label":"Flagged","type":"boolean"}""");
        type["fields"]!["resolution"]!["editWhen"] = "assigned";
        type["fields"]!["resolution"]!["readRoles"]!.AsArray().Add("assignee");
        type["conditions"]!["flag"] =
            JsonNode.Parse("""{"label":"Issue is flagged","field":"flagged","operator":"equals","value":true}""");
        var close = type["workflow"]!["transitions"]!["close"]!.AsObject();
        close.Remove("requiredFields");
        close["requiredFieldsWhen"] = JsonNode.Parse("""{"resolution":"flag"}""");
        close["runWhen"] = "assigned";
        definition["roles"]!["assignee"]!["documents"]!["issue"]!["conditionalTransitions"] =
            JsonNode.Parse("""{"close":"assigned"}""");
        definition["roles"]!["admin"]!["workspaceActions"]!.AsArray().Add("manageDocumentGrants");
        return definition;
    }

    [Fact]
    public async Task ReusableConditionsApplyToReadsEditsAndCloseOnEachRecord()
    {
        await using var host = fixture.OpenHost(false);
        var definition = ConditionalIssueDefinition();
        definition["documentTypes"]!["issue"]!["workflow"]!["transitions"]!["close"]!.AsObject().Remove("checks");
        var workspace = await Activate(host, definition);
        using var admin = host.As("admin", "issue-admins", "issue-editors");
        using var assignee = host.As("lukas", "issue-assignees");
        using var lukas = host.As("lukas", "issue-editors");

        async Task<Guid> Started(HttpClient client, string title, string owner, bool flagged)
        {
            var id = await CreateDocument(client, workspace, "issue", new { title, assignee = owner, flagged });
            await Transition(client, DocumentUrl(workspace, id), "start", 1);
            return id;
        }

        var mine = await Started(admin, "A flagged", "lukas", true);
        var other = await Started(admin, "B colleague", "iris", false);
        var optional = await Started(admin, "C optional", "lukas", false);
        var mineUrl = DocumentUrl(workspace, mine);
        var otherUrl = DocumentUrl(workspace, other);
        await Error(await assignee.GetAsync(otherUrl), HttpStatusCode.Forbidden);
        await GrantIncomingRead(admin, workspace, other, "lukas");
        var page = await assignee.GetFromJsonAsync<JsonElement>(ViewUrl(workspace, "openIssues") + "&language=de");
        Assert.Equal(3, page.GetProperty("total").GetInt32());
        var rows = page.GetProperty("items").EnumerateArray().ToDictionary(r => r.GetProperty("documentId").GetGuid(),
            r => r.GetProperty("capabilities"));
        Assert.Equal("resolution",
            Assert.Single(rows[mine].GetProperty("transitions").GetProperty("close").GetProperty("requiredFields")
                .EnumerateArray()).GetString());
        Assert.Empty(rows[optional].GetProperty("transitions").GetProperty("close").GetProperty("requiredFields")
            .EnumerateArray());
        Assert.False(rows[other].GetProperty("transitions").TryGetProperty("close", out _));
        Assert.Empty(rows[mine].GetProperty("editableFields").EnumerateArray());
        await Error(await assignee.PostAsJsonAsync(mineUrl + "/transitions/close", new { expectedRevision = 2 }),
            HttpStatusCode.UnprocessableEntity, "required_field");
        await Error(
            await assignee.PostAsJsonAsync(mineUrl + "/transitions/close",
                new { fields = new { resolution = "Fixed" } }), HttpStatusCode.Forbidden);
        // A type-wide editor grant and a proposed reassignment cannot bypass the stored-record restriction.
        await Error(
            await lukas.PostAsJsonAsync(otherUrl + "/transitions/close", new { fields = new { assignee = "lukas" } }),
            HttpStatusCode.Forbidden);
        await Error(
            await Send(lukas, HttpMethod.Patch, otherUrl,
                new { fields = new { assignee = "lukas", resolution = "Fixed" } }), HttpStatusCode.Forbidden);
        await Write(lukas, HttpMethod.Patch, mineUrl,
            new { expectedRevision = 2, fields = new { resolution = "Fixed" } }, HttpStatusCode.OK);
        await Transition(assignee, mineUrl, "close", 3);
        var optionalUrl = DocumentUrl(workspace, optional);
        await Error(
            await lukas.PostAsJsonAsync(optionalUrl + "/transitions/close", new { fields = new { flagged = true } }),
            HttpStatusCode.UnprocessableEntity, "required_field");
        await Transition(assignee, optionalUrl, "close", 2);
    }

    [Fact]
    public async Task ConditionalGrantsCombineAcrossRolesAndHidePrivateValidationInputs()
    {
        await using var host = fixture.OpenHost(false);
        var definition = ConditionalIssueDefinition();
        var issue = definition["documentTypes"]!["issue"]!;
        issue["fields"]!["flagged"]!["readRoles"] = new JsonArray("admin");
        issue["conditions"]!["unflagged"] =
            JsonNode.Parse("""{"label":"Unflagged","field":"flagged","operator":"notEquals","value":true}""");
        issue["workflow"]!["transitions"]!["close"]!.AsObject().Remove("runWhen");
        var grants = definition["roles"]!["assignee"]!["documents"]!["issue"]!;
        grants["readWhen"] = JsonNode.Parse("""[{"condition":"unflagged"}]""");
        var workspace = await Activate(host, definition);
        using var admin = host.As("manager", "issue-admins", "issue-editors");
        using var lukas = host.As("lukas", "issue-assignees");
        using var closer = host.As("lukas", "issue-assignees", "issue-closers");
        var visible = await CreateDocument(admin, workspace, "issue",
            new { title = "Visible", flagged = false, assignee = "iris" });
        var secret = await CreateDocument(admin, workspace, "issue",
            new { title = "Flagged", flagged = true, assignee = "iris" });
        await CreateIssue(admin, workspace, "No Boolean value");
        await AssertViewPage(lukas, ViewUrl(workspace, "openIssues"), 1, visible);
        var url = DocumentUrl(workspace, secret);
        await Transition(admin, url, "start", 1);
        await GrantIncomingRead(admin, workspace, secret, "lukas");
        await Error(await lukas.PostAsJsonAsync(url + "/transitions/close", new { }), HttpStatusCode.Forbidden);
        var effective = (await closer.GetFromJsonAsync<JsonElement>(url)).GetProperty("capabilities");
        Assert.Empty(effective.GetProperty("transitions").GetProperty("close").GetProperty("requiredFields")
            .EnumerateArray());
        await Error(await closer.PostAsJsonAsync(url + "/transitions/close", new { }),
            HttpStatusCode.UnprocessableEntity, "validation_failed");
    }

    [Fact]
    public async Task PendingCloseRechecksTheSharedConditionForTheSubmitter()
    {
        await using var receiver = await WorkflowReceiver.Start();
        await using var host = fixture.OpenHost();
        var definition = ConditionalIssueDefinition();
        var workspace = await Activate(host, definition, receiver);
        using var admin = host.As("lukas", "issue-admins", "issue-editors");
        var id = await CreateDocument(admin, workspace, "issue",
            new { title = "Pending", assignee = "lukas", flagged = false });
        var url = DocumentUrl(workspace, id);
        await Transition(admin, url, "start", 1);
        var result = await Write(admin, HttpMethod.Post, url + "/transitions/close", new { expectedRevision = 2 },
            HttpStatusCode.Accepted);
        var check = await receiver.NextCheck();
        var pending = (await admin.GetFromJsonAsync<JsonElement>(url)).GetProperty("capabilities");
        Assert.True(pending.GetProperty("pending").GetBoolean());
        Assert.Empty(pending.GetProperty("transitions").EnumerateObject());
        definition["documentTypes"]!["issue"]!["conditions"]!["assigned"]!["operator"] = "notEquals";
        var proposal = await StageMigration(admin, workspace, definition);
        await Write(admin, HttpMethod.Post, ProposalPath(workspace, proposal) + "/apply", new { }, HttpStatusCode.OK);
        check.Response.SetResult(new WorkflowReceiver.Reply(200, true));
        var cancelled = await WaitForAttempt(admin, url + "/attempts/" + result.GetProperty("attemptId").GetGuid(),
            "cancelled");
        Assert.Equal("permission_revoked", String(cancelled, "reason"));
        Assert.Equal("inProgress", String(await admin.GetFromJsonAsync<JsonElement>(url), "state"));
    }

    [Fact]
    public async Task PublishedAppearanceSurvivesRestartAndReadPoliciesProtectItsCatalog()
    {
        await using var host = fixture.OpenHost(false);
        var definition = ConditionalIssueDefinition();
        definition["roles"]!["designer"] =
            JsonNode.Parse("""{"workspaceActions":["readDefinition","editDefinition"]}""");
        definition["claimMappings"]!.AsArray()
            .Add(JsonNode.Parse("""{"claim":"groups","value":"designers","role":"designer"}"""));
        var workspace = await Activate(host, definition);
        using var admin = host.As("admin", "issue-admins", "issue-editors");
        using var designer = host.As("designer", "designers");
        using var reader = host.As("lukas", "issue-assignees");
        var view = ViewUrl(workspace, "myOpenIssues");
        var issue = await CreateDocument(admin, workspace, "issue", new { title = "Styled", assignee = "lukas" });
        await CreateDocument(admin, workspace, "issue", new { title = "Hidden", assignee = "iris" });
        var appearance = definition["appearance"]!;
        appearance["workspace"] = JsonNode.Parse("""{"color":"#123456","icon":"diamond"}""");
        appearance["states"] = JsonNode.Parse("""{"issue":{"todo":{"color":"#fedcba"}}}""");
        appearance["people"] = JsonNode.Parse("""{"lukas":{"icon":"check"},"iris":{"icon":"star"}}""");
        appearance["records"] = new JsonObject { [issue.ToString()] = JsonNode.Parse("""{"icon":"flag"}""") };
        var proposal = await StageMigration(designer, workspace, definition);
        var draft = await designer.GetFromJsonAsync<JsonElement>(ProposalPath(workspace, proposal));
        Assert.Contains("#123456", draft.GetRawText());
        Assert.DoesNotContain("#123456", (await reader.GetFromJsonAsync<JsonElement>(view)).GetRawText());
        await Write(admin, HttpMethod.Post, ProposalPath(workspace, proposal) + "/apply", new { }, HttpStatusCode.OK);
        await using var restarted = fixture.OpenHost(false);
        using var board = restarted.As("lukas", "issue-assignees");
        var published = (await board.GetFromJsonAsync<JsonElement>(view)).GetProperty("appearance");
        Assert.Equal("#123456", String(published.GetProperty("workspace"), "color"));
        Assert.Equal("diamond", String(published.GetProperty("workspace"), "icon"));
        Assert.Equal("#fedcba",
            String(published.GetProperty("states").GetProperty("issue").GetProperty("todo"), "color"));
        Assert.Equal("lukas", Assert.Single(published.GetProperty("people").EnumerateObject()).Name);
        Assert.Equal("flag", String(published.GetProperty("records").GetProperty(issue.ToString()), "icon"));
        var export = await designer.GetFromJsonAsync<JsonElement>(DefinitionUrl(workspace) + "/export");
        Assert.True(JsonElement.DeepEquals(export.GetProperty("appearance"),
            JsonSerializer.SerializeToElement(appearance)));
        await Error(await board.GetAsync(DefinitionUrl(workspace) + "/export"), HttpStatusCode.Forbidden);
        definition["documentTypes"]!["issue"]!["conditions"]!["assigned"]!["operator"] = "notEquals";
        await Error(await designer.PostAsJsonAsync(ProposalCollection(workspace), definition),
            HttpStatusCode.Forbidden);
        definition["documentTypes"]!["issue"]!["conditions"]!["assigned"]!["operator"] = "equals";
        appearance.AsObject().Remove("states");
        var reset = await StageMigration(designer, workspace, definition);
        await Write(admin, HttpMethod.Post, ProposalPath(workspace, reset) + "/apply", new { }, HttpStatusCode.OK);
        var updated = (await board.GetFromJsonAsync<JsonElement>(view)).GetProperty("appearance");
        Assert.Empty(updated.GetProperty("states").EnumerateObject());
    }
}