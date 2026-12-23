using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MultipleChecksCommitOnlyAfterAllReceiversAccept(bool firstDeclines)
    {
        var definition = Example("issue-tracker");
        definition["documentTypes"]!["issue"]!["workflow"]!["transitions"]!["close"]!["checks"] =
            new JsonArray("issue-review", "inventory-service");
        await using var review = await WorkflowReceiver.Start();
        await using var inventory = await WorkflowReceiver.Start();
        await using var host = fixture.OpenHost();
        var workspace = await Activate(host, definition, review);
        var bindings = host.Services.GetRequiredService<IConfiguration>();
        bindings[$"Destinations:{workspace}:inventory-service:Endpoint"] = inventory.BaseAddress + "/check";
        bindings[$"Destinations:{workspace}:inventory-service:ReceiverSubject"] = "inventory";
        using var editor = host.As("lukas", "issue-editors");
        var id = await CreateIssue(editor, workspace, "Return requires both reviews");
        var url = DocumentUrl(workspace, id);
        await Transition(editor, url, "start", 1);
        var staged = await Write(editor, HttpMethod.Post, url + "/transitions/close",
            new { expectedRevision = 2, fields = new { resolution = "Received return" } }, HttpStatusCode.Accepted);

        var first = await review.NextCheck();
        var second = await inventory.NextCheck();
        Assert.NotEqual(first.Id, second.Id);
        using var inventoryActor = host.As("inventory", "issue-services");
        var checks = $"/api/workspaces/{workspace}/checks/";
        await Error(await inventoryActor.GetAsync(checks + first.Id), HttpStatusCode.Forbidden);
        var proposal = await inventoryActor.GetFromJsonAsync<JsonElement>(checks + second.Id);
        Assert.Equal(staged.GetProperty("attemptId").GetGuid(), proposal.GetProperty("attemptId").GetGuid());

        first.Response.SetResult(firstDeclines
            ? new WorkflowReceiver.Reply(200, false, " \t ")
            : new WorkflowReceiver.Reply(200, true));
        await WaitForLateCheckReply(first.Id);
        Assert.Equal("inProgress", String(await editor.GetFromJsonAsync<JsonElement>(url), "state"));
        Assert.Equal(0L, await NotificationCount(workspace, id));

        if (firstDeclines)
        {
            var attemptPath = url + "/attempts/" + staged.GetProperty("attemptId").GetGuid();
            var declined = await WaitForAttempt(editor, attemptPath, "declined");
            Assert.Equal("The receiver declined this transition.", String(declined, "reason"));
            // Earlier releases persisted blank receiver reasons. An old attempt uses the same read contract.
            await using var database = new NpgsqlConnection(fixture.ConnectionString);
            await database.OpenAsync();
            await using var legacy =
                new NpgsqlCommand("UPDATE transition_attempts SET reason=' ' WHERE id=$1", database);
            legacy.Parameters.AddWithValue(staged.GetProperty("attemptId").GetGuid());
            Assert.Equal(1, await legacy.ExecuteNonQueryAsync());
            Assert.Equal("The receiver declined this transition.",
                String(await editor.GetFromJsonAsync<JsonElement>(attemptPath), "reason"));
            await Error(await inventoryActor.GetAsync(checks + second.Id), HttpStatusCode.Conflict, "attempt_finished");
            second.Response.SetResult(new WorkflowReceiver.Reply(200, true));
            await WaitForLateCheckReply(second.Id);
            Assert.Equal(0L, await NotificationCount(workspace, id));
            var current = await editor.GetFromJsonAsync<JsonElement>(url);
            Assert.Equal(2, Revision(current));
            Assert.DoesNotContain("Received return", current.GetRawText());
            await Transition(editor, url, "review", 2);
            return;
        }

        second.Response.SetResult(new WorkflowReceiver.Reply(200, true));
        Assert.Equal(3, Revision(await review.NextNotification()));
        Assert.Equal("done", String(await editor.GetFromJsonAsync<JsonElement>(url), "state"));
        Assert.Equal(1L, await NotificationCount(workspace, id));
    }

    [Fact]
    public async Task ACheckerSeesPreservedDeletedLinksOnlyWithItsCurrentTargetAccess()
    {
        await using var receiver = await WorkflowReceiver.Start();
        await using var host = fixture.OpenHost();
        var definition = Example("issue-tracker");
        definition["documentTypes"]!["issue"]!["fields"]!["project"]!["showRestrictedIds"] = true;
        var workspace = await Activate(host, definition, receiver);
        using var editor = host.As("editor", "issue-editors");
        using var custodian = host.As("custodian", "issue-deleters");
        var project = await CreateDocument(editor, workspace, "project", new { name = "Private project" });
        var issue = await CreateDocument(editor, workspace, "issue", new { title = "Uses the project", project });
        var url = DocumentUrl(workspace, issue);
        await Transition(editor, url, "start", 1);
        await Write(editor, HttpMethod.Post, url + "/transitions/close",
            new { expectedRevision = 2, fields = new { resolution = "check project" } }, HttpStatusCode.Accepted);
        var check = await receiver.NextCheck();
        var checkPath = $"/api/workspaces/{workspace}/checks/{check.Id}";
        using var authorized = host.As("purchasing", "issue-services", "issue-editors");
        var before = await authorized.GetFromJsonAsync<JsonElement>(checkPath);
        Assert.Equal(project, before.GetProperty("fields").GetProperty("project").GetGuid());
        Assert.False(before.TryGetProperty("deletedReferences", out _));
        var target = DocumentUrl(workspace, project);
        await Write(editor, HttpMethod.Post, target + "/archive", new { expectedRevision = 1 }, HttpStatusCode.OK);
        await Write(custodian, HttpMethod.Post, target + "/delete", new { expectedRevision = 2 }, HttpStatusCode.OK);
        var after = await authorized.GetFromJsonAsync<JsonElement>(checkPath);
        Assert.Equal("project", Assert.Single(after.GetProperty("deletedReferences").EnumerateArray()).GetString());
        Assert.Equal(project,
            Assert.Single(after.GetProperty("deletedReferenceIds").GetProperty("project").EnumerateArray()).GetGuid());
        using var restricted = host.As("purchasing", "issue-services");
        var protectedView = await restricted.GetFromJsonAsync<JsonElement>(checkPath);
        Assert.Equal(project,
            Assert.Single(protectedView.GetProperty("restrictedReferences").GetProperty("project").EnumerateArray())
                .GetGuid());
        Assert.False(protectedView.TryGetProperty("deletedReferences", out _));
        Assert.False(protectedView.TryGetProperty("deletedReferenceIds", out _));
        check.Response.SetResult(new WorkflowReceiver.Reply(200, true));
        Assert.Equal(3, Revision(await receiver.NextNotification()));
    }
}