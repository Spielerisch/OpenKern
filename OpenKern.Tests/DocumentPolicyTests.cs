using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.DataAccess;
using OpenKern.CrossCutting.Persistence;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task MalformedDirectGrantSubjectsAreRejectedBeforeWritingOrAuditing()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        definition["roles"]!["admin"]!["workspaceActions"]!.AsArray().Add("manageDocumentGrants");
        var workspace = await Activate(host, definition);
        using var manager = host.As("manager", "issue-admins", "issue-editors", "issue-audit-readers");
        var issue = await CreateIssue(manager, workspace, "Grant validation");
        var document = DocumentUrl(workspace, issue);
        await GrantIncomingRead(manager, workspace, issue, "colleague");
        var history = $"/api/workspaces/{workspace}/history";
        var before = await manager.GetFromJsonAsync<JsonElement>(history);
        var invalid = new { issuer = WorkspaceApiHost.Issuer, subject = "colleague\0suffix" };
        foreach (var method in new[] { HttpMethod.Put, HttpMethod.Delete })
            await Error(await Send(manager, method, document + "/read-grants", invalid),
                HttpStatusCode.UnprocessableEntity, "invalid_grantee");
        Assert.True(JsonElement.DeepEquals(before, await manager.GetFromJsonAsync<JsonElement>(history)));
        using var colleague = host.As("colleague");
        using var read = await colleague.GetAsync(document);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
    }

    [Fact]
    public async Task ConcurrentDuplicateDocumentGrantsAndRevocationsAuditOnlyChanges()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        definition["roles"]!["admin"]!["workspaceActions"]!.AsArray().Add("manageDocumentGrants");
        var workspace = await Activate(host, definition);
        using var manager = host.As("manager", "issue-admins", "issue-editors", "issue-audit-readers");
        using var colleague = host.As("colleague");
        var issue = await CreateIssue(manager, workspace, "Concurrent grants");
        var url = DocumentUrl(workspace, issue);
        var grantee = new { issuer = WorkspaceApiHost.Issuer, subject = "colleague" };

        async Task ChangeAsync(HttpClient client, HttpMethod method)
        {
            using var response = await Send(client, method, url + "/read-grants", grantee);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        await Task.WhenAll(ChangeAsync(manager, HttpMethod.Put), ChangeAsync(manager, HttpMethod.Put));
        Assert.Equal(issue, (await colleague.GetFromJsonAsync<JsonElement>(url)).GetProperty("documentId").GetGuid());
        await Task.WhenAll(ChangeAsync(manager, HttpMethod.Delete), ChangeAsync(manager, HttpMethod.Delete));
        await Error(await colleague.GetAsync(url), HttpStatusCode.Forbidden);

        var history = await manager.GetFromJsonAsync<JsonElement>($"/api/workspaces/{workspace}/history");
        foreach (var action in new[] { "document_read_granted", "document_read_revoked" })
        {
            var entry = Assert.Single(history.EnumerateArray(), e => String(e, "action") == action);
            Assert.Equal(issue, entry.GetProperty("documentId").GetGuid());
            Assert.Equal(grantee.issuer, String(entry, "targetIssuer"));
            Assert.Equal(grantee.subject, String(entry, "targetSubject"));
        }
    }

    [Fact]
    public async Task AttemptReaderAndAuthorizationShareOneSnapshotUntilDisposal()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        definition["roles"]!["admin"]!["workspaceActions"]!.AsArray().Add("manageDocumentGrants");
        var workspace = await Activate(host, definition);
        using var manager = host.As("manager", "issue-admins", "issue-editors");
        var issue = await CreateIssue(manager, workspace, "Snapshot");
        var actor = new ActorIdentity(WorkspaceApiHost.Issuer, "colleague");
        await using var scope = host.Services.CreateAsyncScope();
        var snapshots = scope.ServiceProvider.GetRequiredService<RepeatableRead>();
        var attempts = scope.ServiceProvider.GetRequiredService<IAttemptReader>();
        var access = scope.ServiceProvider.GetRequiredService<IDocumentAccess>();

        await using (await snapshots.BeginAsync(default))
        {
            Assert.Equal("todo", await attempts.CurrentStateAsync(workspace, issue, default));
            // Both writes commit in separate HTTP scopes after the first read fixes the snapshot.
            await Transition(manager, DocumentUrl(workspace, issue), "start", 1);
            await GrantIncomingRead(manager, workspace, issue, actor.Subject);
            var reader = await access.ForActorAsync(workspace, actor, default);
            Assert.False(reader.CanReadDocument("issue", issue));
            Assert.Equal("todo", await attempts.CurrentStateAsync(workspace, issue, default));
        }

        var current = await access.ForActorAsync(workspace, actor, default);
        Assert.True(current.CanReadDocument("issue", issue));
        Assert.Equal("inProgress", await attempts.CurrentStateAsync(workspace, issue, default));
    }

    [Fact]
    public async Task AssigneesCreatorsAndDirectGrantsUseTheLiveDocument()
    {
        await using var host = fixture.OpenHost(false);
        var def = Example("issue-tracker");
        def["roles"]!["admin"]!["workspaceActions"]!.AsArray().Add("manageDocumentGrants");
        var workspace = await Activate(host, def);
        using var manager = host.As("author", "issue-editors", "issue-admins");
        using var author = host.As("author", "issue-authors");
        using var mia = host.As("mia", "issue-assignees");
        using var lukas = host.As("lukas", "issue-assignees");
        var project = await CreateDocument(manager, workspace, "project", new { name = "Policy tests" });
        var issue = await CreateDocument(manager, workspace, "issue",
            new { title = "Mine", assignee = "lukas", project });
        await GrantIncomingRead(manager, workspace, project, "lukas");
        var url = DocumentUrl(workspace, issue);
        var list = DocumentUrl(workspace, project) + "/incoming?ownerType=issue&field=project";
        await AssertViewPage(lukas, ViewUrl(workspace, "myOpenIssues"), 1, issue);
        await AssertViewPage(mia, ViewUrl(workspace, "myOpenIssues"), 0);
        await AssertIncoming(lukas, list, issue);
        await Error(await mia.GetAsync(url), HttpStatusCode.Forbidden);
        await Write(manager, HttpMethod.Patch, url, new { fields = new { assignee = "mia" } }, HttpStatusCode.OK);
        await Error(await lukas.GetAsync(url), HttpStatusCode.Forbidden);
        await AssertIncoming(lukas, list);
        await AssertViewPage(mia, ViewUrl(workspace, "myOpenIssues"), 1, issue);
        await AssertViewPage(lukas, ViewUrl(workspace, "myOpenIssues"), 0);
        Assert.Equal(issue, (await author.GetFromJsonAsync<JsonElement>(url)).GetProperty("documentId").GetGuid());
    }

    [Fact]
    public async Task StateRestrictionNarrowsBothDirectAndConditionalReadGrants()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        definition["documentTypes"]!["issue"]!["actionStates"] = JsonNode.Parse("""{"read":["inProgress"]}""");
        definition["roles"]!["admin"]!["workspaceActions"]!.AsArray().Add("manageDocumentGrants");
        var workspace = await Activate(host, definition);
        using var editor = host.As("editor", "issue-admins", "issue-editors");
        using var assignee = host.As("mia", "issue-assignees");
        using var colleague = host.As("tom", "issue-reviewers");
        using var ungranted = host.As("sam", "issue-reviewers");
        var id = await CreateDocument(editor, workspace, "issue", new { title = "Assigned", assignee = "mia" });
        var url = DocumentUrl(workspace, id);
        await GrantIncomingRead(editor, workspace, id, "tom");
        await Error(await editor.GetAsync(url), HttpStatusCode.Forbidden);
        await Error(await assignee.GetAsync(url), HttpStatusCode.Forbidden);
        await Error(await colleague.GetAsync(url), HttpStatusCode.Forbidden);
        await Transition(editor, url, "start", 1);
        Assert.Equal(id, (await editor.GetFromJsonAsync<JsonElement>(url)).GetProperty("documentId").GetGuid());
        await Error(await ungranted.GetAsync(url), HttpStatusCode.Forbidden);
        await AssertViewPage(assignee, ViewUrl(workspace, "myOpenIssues"), 1, id);
        Assert.Equal(id, (await colleague.GetFromJsonAsync<JsonElement>(url)).GetProperty("documentId").GetGuid());
        await Transition(editor, url, "review", 2);
        await Error(await editor.GetAsync(url), HttpStatusCode.Forbidden);
        await Error(await colleague.GetAsync(url), HttpStatusCode.Forbidden);
        await AssertViewPage(assignee, ViewUrl(workspace, "myOpenIssues"), 0);
    }

    [Fact]
    public async Task StateRestrictedFieldsAreOmittedFromViewPredicatesCountsAndHistory()
    {
        await using var host = fixture.OpenHost(false);
        var def = Example("issue-tracker");
        var type = def["documentTypes"]!["issue"]!;
        def["roles"]!["admin"]!["workspaceActions"]!.AsArray().Add("manageDocumentGrants");
        type["fields"]!["description"] =
            JsonNode.Parse("""{"label":"Description","type":"text","readStates":["todo"]}""");
        type["fields"]!["flagged"] = JsonNode.Parse("""{"label":"Flagged","type":"boolean"}""");
        def["roles"]!["assignee"]!["documents"]!["issue"]!["actions"] = new JsonArray("readHistory");
        def["views"]!["triage"] = JsonNode.Parse("""
                                                 {"label":"Triage","typeId":"issue","columns":["description","flagged"],"sort":{"field":"description","direction":"asc"},
                                                  "filter":{"match":"any","conditions":[{"field":"flagged","operator":"equals","value":true},
                                                    {"field":"description","operator":"lengthGreaterThan","value":3}]}}
                                                 """);
        var workspace = await Activate(host, def);
        using var manager = host.As("manager", "issue-editors", "issue-admins");
        using var reader = host.As("lukas", "issue-assignees");

        Task<Guid> Issue(string description, bool flagged, string assignee = "lukas")
        {
            return CreateDocument(manager, workspace, "issue",
                new { title = "Triage", description, flagged, assignee });
        }

        var a = await Issue("Motor", false);
        var b = await Issue("Bearing", true);
        await Transition(manager, DocumentUrl(workspace, b), "start", 1);
        await Issue("Valve", true, "mia");
        await Issue("Pin", false);
        await AssertViewPage(reader, ViewUrl(workspace, "triage"), 1, a);
        using var restricted = host.As("restricted", "issue-reviewers");
        await GrantIncomingRead(manager, workspace, b, "restricted");
        await Error(await restricted.GetAsync(ViewUrl(workspace, "triage")), HttpStatusCode.Forbidden);
        var past = await reader.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, b) + "/revisions/1");
        Assert.False(past.GetProperty("fields").TryGetProperty("description", out _));
        Assert.False(past.GetProperty("changes").TryGetProperty("description", out _));
    }

    [Fact]
    public async Task ResolutionLocksAfterCloseAndPendingChecksReauthorizeChangedEditStates()
    {
        await using var receiver = await WorkflowReceiver.Start();
        await using var host = fixture.OpenHost();
        var def = Example("issue-tracker");
        var workspace = await Activate(host, def, receiver);
        using var editor = host.As("lukas", "issue-editors", "issue-admins");

        async Task<(string Document, string Attempt)> StartClose(HttpClient client)
        {
            var url = DocumentUrl(workspace, await CreateIssue(client, workspace, "Close test"));
            await Transition(client, url, "start", 1);
            var result = await Write(client, HttpMethod.Post, url + "/transitions/close",
                new { expectedRevision = 2, fields = new { resolution = "Fixed" } }, HttpStatusCode.Accepted);
            return (url, url + "/attempts/" + result.GetProperty("attemptId").GetGuid());
        }

        var closed = await StartClose(editor);
        (await receiver.NextCheck()).Response.SetResult(new WorkflowReceiver.Reply(200, true));
        await WaitForAttempt(editor, closed.Attempt, "accepted");
        await Error(await editor.PatchAsJsonAsync(closed.Document, new { fields = new { resolution = "Changed" } }),
            HttpStatusCode.Forbidden);
        Assert.Equal(3, (await editor.GetFromJsonAsync<JsonElement>(closed.Document + "/history")).GetArrayLength());
        var pending = await StartClose(editor);
        var check = await receiver.NextCheck();
        def["documentTypes"]!["issue"]!["fields"]!["resolution"]!["editStates"] = new JsonArray("todo");
        var staged = await StageMigration(editor, workspace, def);
        await Write(editor, HttpMethod.Post, ProposalPath(workspace, staged) + "/apply", new { }, HttpStatusCode.OK);
        check.Response.SetResult(new WorkflowReceiver.Reply(200, true));
        var failed = await WaitForAttempt(editor, pending.Attempt, "cancelled");
        Assert.Equal("permission_revoked", String(failed, "reason"));
        Assert.Equal(2, Revision(await editor.GetFromJsonAsync<JsonElement>(pending.Document)));
    }
}
