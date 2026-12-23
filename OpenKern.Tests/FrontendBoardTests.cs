using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task RecordHeadingUsesTheConfiguredFieldOnlyWhenItsValueIsReadable()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        definition["documentTypes"]!["issue"]!["displayField"] = "resolution";
        var workspace = await Activate(host, definition);
        using var editor = host.As("editor", "issue-editors");
        using var assignee = host.As("lukas", "issue-assignees");
        var id = await CreateDocument(editor, workspace, "issue",
            new { title = "Read access", assignee = "lukas", resolution = "Editor-only heading" });

        var path = DocumentUrl(workspace, id);
        var allowed = await editor.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("resolution", String(allowed, "displayField"));
        var restricted = await assignee.GetFromJsonAsync<JsonElement>(path);
        Assert.False(restricted.TryGetProperty("displayField", out _));
        Assert.DoesNotContain("Editor-only heading", restricted.GetRawText());
        Assert.Equal(String(allowed, "number"), String(restricted, "number"));
    }

    [Fact]
    public async Task AssigneeDiscoversAndOpensMyIssuesWithoutDefinitionAccess()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        definition["translations"]!["de"]!["label"] = "Lukas Teamboard";
        var views = definition["views"]!;
        views["privateSort"] = views["openIssues"]!.DeepClone();
        views["privateSort"]!["sort"]!["field"] = "resolution";
        definition["roles"]!["admin"]!["workspaceActions"]!.AsArray().Add("manageDocumentGrants");
        var workspace = await Activate(host, definition);
        var inventory = await Activate(host, Example("inventory"));
        using var lukas = host.As("lukas", "issue-assignees");
        using var admin = host.As("admin", "issue-admins", "issue-editors");
        using var guest = host.As("board-guest");
        var mine = await CreateDocument(admin, workspace, "issue", new { title = "Mine", assignee = "lukas" });
        await CreateDocument(admin, workspace, "issue", new { title = "Another issue", assignee = "maya" });

        var catalog = await lukas.GetFromJsonAsync<JsonElement>("/api/workspaces?language=de");
        Assert.Equal("lukas", String(catalog, "subject"));
        var entry = catalog.GetProperty("workspaces").EnumerateArray()
            .Single(w => String(w, "label") == "Lukas Teamboard");
        Assert.Equal(workspace, entry.GetProperty("workspaceId").GetGuid());
        Assert.DoesNotContain(inventory.ToString(), catalog.GetRawText());
        Assert.Empty(entry.GetProperty("workspaceActions").EnumerateArray());
        var url = "/api/workspaces/" + entry.GetProperty("workspaceId").GetGuid();
        var available = await lukas.GetFromJsonAsync<JsonElement>(url + "/views");
        var view = available.EnumerateArray().Single(v => String(v, "label") == "My open issues");
        Assert.DoesNotContain("privateSort", available.GetRawText());
        await AssertViewPage(lukas, url + "/views/run?viewId=" + String(view, "viewId"), 1, mine);
        await Error(await lukas.GetAsync(url + "/definition"), HttpStatusCode.Forbidden);
        await Error(await lukas.GetAsync(ViewUrl(workspace, "privateSort")), HttpStatusCode.Forbidden);

        Assert.DoesNotContain(workspace.ToString(), await guest.GetStringAsync("/api/workspaces"));
        await GrantIncomingRead(admin, workspace, mine, "board-guest");
        Assert.Contains(workspace.ToString(), await guest.GetStringAsync("/api/workspaces"));
        Assert.Contains("openIssues", await guest.GetStringAsync(url + "/views"));
        definition["documentTypes"]!["issue"]!["actionStates"] = JsonNode.Parse("""{"read":["todo"]}""");
        var proposal = await StageMigration(admin, workspace, definition);
        await Write(admin, HttpMethod.Post, ProposalPath(workspace, proposal) + "/apply", new { }, HttpStatusCode.OK);
        await Transition(admin, DocumentUrl(workspace, mine), "start", 1);
        Assert.DoesNotContain(workspace.ToString(), await guest.GetStringAsync("/api/workspaces"));
        await Error(await guest.GetAsync(url + "/views"), HttpStatusCode.Forbidden);
        definition["documentTypes"]!["issue"]!.AsObject().Remove("actionStates");
        var restoreRead = await StageMigration(admin, workspace, definition);
        await Write(admin, HttpMethod.Post, ProposalPath(workspace, restoreRead) + "/apply", new { },
            HttpStatusCode.OK);
        Assert.Contains(workspace.ToString(), await guest.GetStringAsync("/api/workspaces"));
        using var revoked = await Send(admin, HttpMethod.Delete, DocumentUrl(workspace, mine) + "/read-grants",
            new { issuer = WorkspaceApiHost.Issuer, subject = "board-guest" });
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        Assert.DoesNotContain(workspace.ToString(), await guest.GetStringAsync("/api/workspaces"));
    }

    [Fact]
    public async Task DiscoveryUsesCurrentRolesAndOnlyPublishedViewLabels()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var workspace = await Activate(host, definition);
        var path = $"/api/workspaces/{workspace}";
        using var admin = host.As("catalog-owner", "issue-admins");
        using var guest = host.As("catalog-reader");
        using var anonymous = host.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/workspaces")).StatusCode);
        await GrantRole(admin, path + "/role-assignments", Binding("catalog-reader", "assignee"));
        var catalog = await guest.GetFromJsonAsync<JsonElement>("/api/workspaces");
        Assert.False(catalog.GetProperty("canCreateWorkspace").GetBoolean());
        Assert.Contains(catalog.GetProperty("workspaces").EnumerateArray(),
            w => w.GetProperty("workspaceId").GetGuid() == workspace);
        definition["translations"]!["de"]!["views"] = JsonNode.Parse("""{"myOpenIssues":"Meine offenen Vorgänge"}""");
        definition["views"]!["newShared"] = definition["views"]!["openIssues"]!.DeepClone();
        var proposal = await StageMigration(admin, workspace, definition);
        var list = path + "/views?language=de-AT";
        Assert.DoesNotContain("newShared", await guest.GetStringAsync(list));
        await Write(admin, HttpMethod.Post, ProposalPath(workspace, proposal) + "/apply", new { }, HttpStatusCode.OK);
        var entries = await guest.GetFromJsonAsync<JsonElement>(list);
        Assert.Contains(entries.EnumerateArray(), v => String(v, "label") == "Meine offenen Vorgänge");
        Assert.Contains(entries.EnumerateArray(), v => String(v, "viewId") == "newShared");
        await AssertViewPage(guest, ViewUrl(workspace, "myOpenIssues"), 0);
        await Error(await guest.GetAsync(path + "/definition"), HttpStatusCode.Forbidden);
        await Error(await guest.GetAsync("/api/workspaces?language=de-u"), HttpStatusCode.BadRequest);
        var actions = (await admin.GetFromJsonAsync<JsonElement>("/api/workspaces")).GetProperty("workspaces")
            .EnumerateArray()
            .Single(w => w.GetProperty("workspaceId").GetGuid() == workspace).GetProperty("workspaceActions");
        Assert.Contains(actions.EnumerateArray(), a => a.GetString() == "applyMigration");
    }

    [Fact]
    public async Task BoardLanesCardsAndCloseInputsFollowTheActiveDefinitionAndPermissions()
    {
        await using var host = fixture.OpenHost(false);
        var definition = ConditionalIssueDefinition();
        var issue = definition["documentTypes"]!["issue"]!;
        issue["workflow"]!["stateOrder"] = new JsonArray("todo", "inProgress", "inReview", "done");
        issue["workflow"]!["transitions"]!["finish"] =
            JsonNode.Parse("""{"label":"Finish","from":"inProgress","to":"done"}""");
        definition["roles"]!["editor"]!["documents"]!["issue"]!["transitions"]!.AsArray().Add("finish");
        definition["views"]!["myOpenIssues"]!["card"]!["flagged"] = "flagged";
        definition["appearance"]!["states"] = JsonNode.Parse("""{"issue":{"done":{"icon":"check"}}}""");
        var workspace = await Activate(host, definition);
        using var editor = host.As("lukas", "issue-editors");
        using var assignee = host.As("lukas", "issue-assignees");
        var project = await CreateDocument(editor, workspace, "project", new { name = "Customer portal" });
        var id = await CreateDocument(editor, workspace, "issue",
            new { title = "Alpha", assignee = "lukas", project, flagged = false });
        await Transition(editor, DocumentUrl(workspace, id), "start", 1);
        await CreateDocument(editor, workspace, "issue",
            new { title = "Bravo", assignee = "lukas", project, flagged = true });
        await CreateDocument(editor, workspace, "issue", new { title = "Hidden", assignee = "iris", project });
        var url = ViewUrl(workspace, "myOpenIssues") + "&language=de&limit=1";
        var first = await editor.GetFromJsonAsync<JsonElement>(url);
        var view = first.GetProperty("presentation");
        var lanes = view.GetProperty("lanes").EnumerateArray().ToArray();
        Assert.Equal(new[] { "todo", "inProgress", "inReview", "done" }, lanes.Select(l => String(l, "stateId")));
        Assert.Equal(new long[] { 1, 1, 0, 0 }, lanes.Select(l => l.GetProperty("count").GetInt64()));
        Assert.Equal("check", String(lanes[3].GetProperty("appearance"), "icon"));
        Assert.Equal("Customer portal", String(view.GetProperty("referenceLabels"), project.ToString()));
        Assert.Equal(1, view.GetProperty("groupCount").GetInt32());
        Assert.Equal("subject", String(view.GetProperty("filters")[0], "actor"));
        Assert.False(first.GetProperty("items")[0].GetProperty("cardFields").GetProperty("flagged").GetBoolean());
        var beyond = await assignee.GetFromJsonAsync<JsonElement>(url + "&offset=10");
        Assert.Empty(beyond.GetProperty("items").EnumerateArray());
        var restricted = beyond.GetProperty("presentation");
        Assert.Equal(0, restricted.GetProperty("groupCount").GetInt32());
        Assert.True(JsonElement.DeepEquals(view.GetProperty("lanes"), restricted.GetProperty("lanes")));
        Assert.DoesNotContain("Customer portal", await assignee.GetStringAsync(url));
        var detail = await editor.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, id) + "?language=de");
        var actions = detail.GetProperty("capabilities").GetProperty("transitions");
        Assert.Equal("done", String(actions.GetProperty("finish"), "targetState"));
        Assert.False(actions.GetProperty("finish").GetProperty("requiresCheck").GetBoolean());
        var close = actions.GetProperty("close");
        Assert.Equal("Schließen", String(close, "label"));
        Assert.Equal("done", String(close, "targetState"));
        Assert.True(close.GetProperty("requiresCheck").GetBoolean());
        Assert.Equal("resolution", Assert.Single(close.GetProperty("inputFields").EnumerateArray()).GetString());
        Assert.Empty(close.GetProperty("requiredFields").EnumerateArray());
        var readonlyDetail = await assignee.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, id));
        Assert.Contains(readonlyDetail.GetProperty("fieldSchema").EnumerateArray(),
            f => String(f, "fieldId") == "resolution");
        Assert.Empty(readonlyDetail.GetProperty("capabilities").GetProperty("editableFields").EnumerateArray());
    }

    [Fact]
    public async Task CurrentPendingCloseSurvivesRefreshAndProjectsOnlyReadableEdits()
    {
        await using var receiver = await WorkflowReceiver.Start();
        await using var host = fixture.OpenHost();
        var workspace = await Activate(host, Example("issue-tracker"), receiver);
        using var editor = host.As("requester", "issue-editors");
        using var assignee = host.As("lukas", "issue-assignees");
        using var other = host.As("maya", "issue-assignees");
        var id = await CreateDocument(editor, workspace, "issue", new { title = "Repair", assignee = "lukas" });
        var url = DocumentUrl(workspace, id);
        await Transition(editor, url, "start", 1);
        var current = url + "/attempts/current?language=de";
        Assert.Equal(HttpStatusCode.NoContent, (await editor.GetAsync(current)).StatusCode);
        var receipt = await Write(editor, HttpMethod.Post, url + "/transitions/close",
            new { expectedRevision = 2, fields = new { resolution = "Verified repair" } }, HttpStatusCode.Accepted);
        var check = await receiver.NextCheck();
        var pending = await editor.GetFromJsonAsync<JsonElement>(current);
        Assert.Equal(receipt.GetProperty("attemptId").GetGuid(), pending.GetProperty("attemptId").GetGuid());
        Assert.Equal("inProgress", String(pending, "sourceState"));
        Assert.Equal("done", String(pending, "targetState"));
        Assert.Equal("Schließen", String(pending, "label"));
        Assert.Equal("Verified repair", String(pending.GetProperty("proposedChanges"), "resolution"));
        var visible = await assignee.GetFromJsonAsync<JsonElement>(current);
        Assert.Empty(visible.GetProperty("proposedChanges").EnumerateObject());
        await Error(await other.GetAsync(current), HttpStatusCode.Forbidden);
        await Error(await assignee.GetAsync(url + "/attempts"), HttpStatusCode.Forbidden);
        check.Response.SetResult(new WorkflowReceiver.Reply(200, true));
        await WaitForAttempt(editor, url + "/attempts/" + receipt.GetProperty("attemptId").GetGuid(), "accepted");
        Assert.Equal(HttpStatusCode.NoContent, (await editor.GetAsync(current)).StatusCode);
        Assert.Equal("Verified repair",
            String((await editor.GetFromJsonAsync<JsonElement>(url)).GetProperty("fields"), "resolution"));
    }
}