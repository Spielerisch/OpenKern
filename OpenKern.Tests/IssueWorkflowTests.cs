using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task IssueTraversesReviewAndClosesOnlyAfterItsAssignedReceiverAccepts()
    {
        await using var receiver = await WorkflowReceiver.Start();
        await using var host = fixture.OpenHost();
        var workspace = await Activate(host, Example("issue-tracker"), receiver);
        using var editor = host.As("lukas", "issue-editors");
        using var closer = host.As("lead", "issue-closers");
        var document = await CreateIssue(editor, workspace, "Login is broken");
        var url = DocumentUrl(workspace, document);

        await Transition(editor, url, "start", 1);
        await Transition(editor, url, "review", 2);
        Assert.Equal("inReview", String(await editor.GetFromJsonAsync<JsonElement>(url), "state"));
        await Transition(editor, url, "resume", 3);
        await Error(await Send(closer, HttpMethod.Post, url + "/transitions/close", new { expectedRevision = 4 }),
            HttpStatusCode.UnprocessableEntity);
        await Error(await Send(closer, HttpMethod.Post, url + "/transitions/close",
                new { expectedRevision = 4, fields = new { resolution = "A closer may not supply this" } }),
            HttpStatusCode.Forbidden);

        var request = new { expectedRevision = 4, fields = new { resolution = "Session repaired" } };
        var key = Guid.NewGuid();
        var staged = await Write(editor, HttpMethod.Post, url + "/transitions/close", request, HttpStatusCode.Accepted,
            key);
        var attempt = staged.GetProperty("attemptId").GetGuid();
        var check = await receiver.NextCheck();
        Assert.Equal("checkId", Assert.Single(check.Envelope.EnumerateObject()).Name);
        using var service = host.As("purchasing", "issue-services");
        var checkUrl = $"/api/workspaces/{workspace}/checks/{check.Id}";
        var proposed = await service.GetFromJsonAsync<JsonElement>(checkUrl);
        Assert.Equal(document, proposed.GetProperty("documentId").GetGuid());
        Assert.Equal(attempt, proposed.GetProperty("attemptId").GetGuid());
        Assert.Equal("Session repaired", String(proposed.GetProperty("fields"), "resolution"));
        using var differentService = host.As("different", "issue-services");
        await Error(await differentService.GetAsync(checkUrl), HttpStatusCode.Forbidden);

        var pending = await editor.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal("inProgress", String(pending, "state"));
        Assert.Equal(4, Revision(pending));
        Assert.DoesNotContain("Session repaired", pending.GetRawText());
        await Error(
            await Send(editor, HttpMethod.Patch, url, new { expectedRevision = 4, fields = new { title = "Blocked" } }),
            HttpStatusCode.Conflict);
        var replay = await Write(editor, HttpMethod.Post, url + "/transitions/close", request, HttpStatusCode.Accepted,
            key);
        Assert.True(JsonElement.DeepEquals(staged, replay));

        check.Response.SetResult(new WorkflowReceiver.Reply(200, true));
        var notification = await receiver.NextNotification();
        Assert.Equal(document, notification.GetProperty("documentId").GetGuid());
        Assert.Equal(5, Revision(notification));
        Assert.Equal(2, notification.EnumerateObject().Count());
        var committed = await editor.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal("done", String(committed, "state"));
        Assert.Equal("Session repaired", String(committed.GetProperty("fields"), "resolution"));
        Assert.Equal(5, Revision(committed));

        await Write(editor, HttpMethod.Patch, url, new { expectedRevision = 5, fields = new { title = "New title" } },
            HttpStatusCode.OK);
        var approved = await service.GetFromJsonAsync<JsonElement>(url + "/revisions/5");
        Assert.Equal("transition", String(approved, "action"));
        Assert.Equal("close", String(approved, "transactionId"));
        Assert.Equal("inProgress", String(approved, "fromState"));
        Assert.Equal("done", String(approved, "toState"));
        Assert.Equal("lukas", String(approved, "actorSubject"));
        Assert.Equal("Login is broken", String(approved.GetProperty("fields"), "title"));
        Assert.Equal("Session repaired", String(approved.GetProperty("changes").GetProperty("resolution"), "newValue"));
        var originalReceipt = await Write(editor, HttpMethod.Post, url + "/transitions/close",
            request, HttpStatusCode.Accepted, key);
        Assert.True(JsonElement.DeepEquals(staged, originalReceipt));
        Assert.Equal(6, (await editor.GetFromJsonAsync<JsonElement>(url + "/history")).GetArrayLength());
    }

    [Theory]
    [InlineData("cancel", "cancelled")]
    [InlineData("decline", "declined")]
    [InlineData("revoke", "cancelled")]
    [InlineData("same-second-claims", "cancelled")]
    [InlineData("older-claims", "cancelled")]
    [InlineData("expire", "expired")]
    public async Task FailedOrCancelledCheckLeavesOriginalDocumentEditable(string outcome, string expectedStatus)
    {
        await using var receiver = await WorkflowReceiver.Start();
        await using var host = fixture.OpenHost();
        var definition = Example("issue-tracker");
        var revokeField = outcome is "revoke" or "same-second-claims" or "older-claims";
        if (revokeField)
        {
            definition["roles"]!["limitedEditor"] = definition["roles"]!["editor"]!.DeepClone();
            definition["claimMappings"]!.AsArray().Add(JsonNode.Parse(
                """{"claim":"groups","value":"limited-editors","role":"limitedEditor"}"""));
        }

        if (outcome == "expire")
            definition["documentTypes"]!["issue"]!["workflow"]!["transitions"]!["close"]!["timeoutSeconds"] = 2;
        if (outcome == "cancel")
        {
            definition["roles"]!["canceller"] =
                JsonNode.Parse("""{"documents":{"issue":{"actions":["cancelTransition"]}}}""");
            definition["claimMappings"]!.AsArray().Add(JsonNode.Parse(
                """{"claim":"groups","value":"emergency-cancellers","role":"canceller"}"""));
        }

        var workspace = await Activate(host, definition, receiver);
        var issuedAt = DateTime.UtcNow.AddMinutes(-1);
        using var editor = host.WithToken("lukas", ["issue-editors"], WorkspaceApiHost.Issuer,
            WorkspaceApiHost.Audience, issuedAt);
        using var supervisor = host.As("supervisor", "issue-editors");
        var document = await CreateIssue(editor, workspace, "Investigate session");
        var url = DocumentUrl(workspace, document);
        await Transition(editor, url, "start", 1);
        var pending = await Write(editor, HttpMethod.Post, url + "/transitions/close",
            new { expectedRevision = 2, fields = new { resolution = "Pending value" } }, HttpStatusCode.Accepted);
        var attempt = url + "/attempts/" + pending.GetProperty("attemptId").GetGuid();
        var check = await receiver.NextCheck();

        if (outcome == "cancel")
        {
            using var unauthorized = host.As("other", "issue-closers");
            await Error(await unauthorized.PostAsJsonAsync(attempt + "/cancel", new { }), HttpStatusCode.Forbidden);
            using var canceller = host.As("operator", "emergency-cancellers");
            await Error(await canceller.GetAsync(attempt), HttpStatusCode.Forbidden);
            var receipt = await Write(canceller, HttpMethod.Post, attempt + "/cancel", new { }, HttpStatusCode.OK);
            Assert.Equal(new[] { "id", "status" }, receipt.EnumerateObject().Select(p => p.Name).Order().ToArray());
            Assert.Equal(pending.GetProperty("attemptId").GetGuid(), receipt.GetProperty("id").GetGuid());
            Assert.Equal("cancelled", String(receipt, "status"));
        }

        if (revokeField)
        {
            // All document and transition grants survive; the Resolution field requires the original role.
            var restrictedAt = outcome == "same-second-claims" ? issuedAt : issuedAt.AddSeconds(1);
            using var limited = host.WithToken("lukas", ["limited-editors"], WorkspaceApiHost.Issuer,
                WorkspaceApiHost.Audience, restrictedAt);
            var visible = await limited.GetFromJsonAsync<JsonElement>(url);
            Assert.DoesNotContain("resolution", visible.GetProperty("fields").GetRawText());
            if (outcome is "same-second-claims" or "older-claims")
            {
                // A later request carrying old grants cannot restore the pending submitter's field access.
                using var oldRequest = await editor.GetAsync(url);
                oldRequest.EnsureSuccessStatusCode();
            }
        }

        if (outcome == "expire")
            await WaitForAttempt(supervisor, attempt, "expired");
        check.Response.SetResult(outcome == "decline"
            ? new WorkflowReceiver.Reply(200, false, "Review budget before closing")
            : new WorkflowReceiver.Reply(200, true));
        if (outcome is "expire" or "cancel")
            await WaitForLateCheckReply(check.Id);
        var status = await WaitForAttempt(supervisor, attempt, expectedStatus);
        if (outcome == "decline")
        {
            Assert.DoesNotContain("Review budget before closing", status.GetRawText());
            Assert.Equal("Review budget before closing",
                String(await editor.GetFromJsonAsync<JsonElement>(attempt), "reason"));
        }

        if (revokeField)
            Assert.Equal("permission_revoked", String(status, "reason"));

        var current = await supervisor.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal("inProgress", String(current, "state"));
        Assert.Equal(2, Revision(current));
        Assert.DoesNotContain("Pending value", current.GetProperty("fields").GetRawText());
        await Write(supervisor, HttpMethod.Patch, url,
            new { expectedRevision = Revision(current), fields = new { title = "Can edit again" } }, HttpStatusCode.OK);
        var history = await supervisor.GetFromJsonAsync<JsonElement>(url + "/history");
        Assert.Equal(3, history.GetArrayLength());
        Assert.DoesNotContain(history.EnumerateArray(), revision =>
            revision.TryGetProperty("toState", out var destination) && destination.GetString() == "done");
        var attempts = await supervisor.GetFromJsonAsync<JsonElement>(url + "/attempts");
        var audit = Assert.Single(attempts.EnumerateArray());
        Assert.Equal(pending.GetProperty("attemptId").GetGuid(), audit.GetProperty("id").GetGuid());
        Assert.Equal(expectedStatus, String(audit, "status"));
        Assert.Equal("inProgress", String(audit, "sourceState"));
        Assert.Equal("done", String(audit, "targetState"));
        Assert.Equal("lukas", String(audit, "submittedBy"));
        Assert.True(audit.GetProperty("finishedAt").GetDateTimeOffset() >=
                    audit.GetProperty("createdAt").GetDateTimeOffset());
        Assert.DoesNotContain("Pending value", audit.GetRawText());
        if (outcome == "cancel") Assert.Equal("operator", String(audit, "cancelledBySubject"));
        using var readOnly = host.As("read-only", "issue-closers");
        await Error(await readOnly.GetAsync(url + "/attempts"), HttpStatusCode.Forbidden);
        Assert.Equal(0L, await NotificationCount(workspace, document));
    }

    [Fact]
    public async Task AmbiguousCheckResponsesRetryUntilTheReceiverExplicitlyApproves()
    {
        await using var receiver = await WorkflowReceiver.Start();
        await using var host = fixture.OpenHost();
        var workspace = await Activate(host, Example("issue-tracker"), receiver);
        using var editor = host.As("editor", "issue-editors");
        var document = await CreateIssue(editor, workspace, "Requires approval");
        var url = DocumentUrl(workspace, document);
        await Transition(editor, url, "start", 1);
        var pending = await Write(editor, HttpMethod.Post, url + "/transitions/close",
            new { expectedRevision = 2, fields = new { resolution = "Staged" } }, HttpStatusCode.Accepted);
        var attempt = url + "/attempts/" + pending.GetProperty("attemptId").GetGuid();
        var check = await receiver.NextCheck();
        WorkflowReceiver.Reply[] ambiguous =
        [
            new(202),
            new(202, true),
            new(200),
            new(204),
            new(200) { RawBody = "{}" },
            new(200) { RawBody = """{"accepted":"true"}""" },
            new(200) { RawBody = """{"accepted":false,"accepted":true}""" }
        ];
        foreach (var reply in ambiguous)
        {
            check.Response.SetResult(reply);
            var retry = await receiver.NextCheck();
            Assert.Equal(check.Id, retry.Id);
            Assert.Equal("pending", String(await editor.GetFromJsonAsync<JsonElement>(attempt), "status"));
            Assert.Equal(2, Revision(await editor.GetFromJsonAsync<JsonElement>(url)));
            Assert.Equal(0L, await NotificationCount(workspace, document));
            check = retry;
        }

        check.Response.SetResult(new WorkflowReceiver.Reply(200, true));
        Assert.Equal(3, Revision(await receiver.NextNotification()));
        Assert.Equal("done", String(await editor.GetFromJsonAsync<JsonElement>(url), "state"));
        Assert.Equal(1L, await NotificationCount(workspace, document));
    }

    [Fact]
    public async Task CloseOnlyActorCanCloseAfterEditorSetsResolutionAndUnavailableCheckRetries()
    {
        await using var receiver = await WorkflowReceiver.Start();
        await using var host = fixture.OpenHost();
        var workspace = await Activate(host, Example("issue-tracker"), receiver);
        using var editor = host.As("editor", "issue-editors");
        using var closer = host.As("lead", "issue-closers", "issue-reviewers");
        var document = await CreateIssue(editor, workspace, "Ready for verification");
        var url = DocumentUrl(workspace, document);
        await Transition(editor, url, "start", 1);
        await Write(editor, HttpMethod.Patch, url,
            new { expectedRevision = 2, fields = new { resolution = "Approved by editor" } }, HttpStatusCode.OK);

        var pending = await Write(closer, HttpMethod.Post, url + "/transitions/close",
            new { expectedRevision = 3 }, HttpStatusCode.Accepted);
        var attempt = url + "/attempts/" + pending.GetProperty("attemptId").GetGuid();
        var first = await receiver.NextCheck();
        first.Response.SetResult(new WorkflowReceiver.Reply(503));
        var retried = await receiver.NextCheck();
        Assert.Equal(first.Id, retried.Id);
        Assert.Equal("pending", String(await closer.GetFromJsonAsync<JsonElement>(attempt), "status"));
        Assert.Equal(3, Revision(await closer.GetFromJsonAsync<JsonElement>(url)));

        // Losing definition review rights leaves the close-only submission authorized.
        using var stillCloser = host.As("lead", "issue-closers");
        await Error(await stillCloser.GetAsync($"/api/workspaces/{workspace}/definition"), HttpStatusCode.Forbidden);
        retried.Response.SetResult(new WorkflowReceiver.Reply(200, true));
        await receiver.NextNotification();
        var committed = await editor.GetFromJsonAsync<JsonElement>(url + "/revisions/4");
        Assert.Equal("lead", String(committed, "actorSubject"));
        Assert.Equal("done", String(committed, "toState"));
        Assert.Empty(committed.GetProperty("changes").EnumerateObject());
        Assert.Equal(1L, await NotificationCount(workspace, document));
    }

    [Fact]
    public async Task OutboxFailureRollsBackTheTransitionHistoryAndReceipt()
    {
        var definition = Example("issue-tracker");
        definition["documentTypes"]!["issue"]!["workflow"]!["transitions"]!["close"]!.AsObject().Remove("checks");
        await using var receiver = await WorkflowReceiver.Start();
        await using var host = fixture.OpenHost();
        var workspace = await Activate(host, definition, receiver);
        using var editor = host.As("lukas", "issue-editors");
        var document = await CreateIssue(editor, workspace, "Before close");
        var url = DocumentUrl(workspace, document);
        await Transition(editor, url, "start", 1);
        var close = new { expectedRevision = 2, fields = new { resolution = "Finished" } };
        var key = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var install = new NpgsqlCommand("""
                                                    CREATE FUNCTION reject_notification_for_test() RETURNS trigger LANGUAGE plpgsql AS $$
                                                    BEGIN
                                                        RAISE EXCEPTION 'injected outbox fault';
                                                    END;
                                                    $$;
                                                    CREATE CONSTRAINT TRIGGER reject_notification AFTER INSERT ON revision_notifications
                                                        DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION reject_notification_for_test();
                                                    """, connection);
        await install.ExecuteNonQueryAsync();
        try
        {
            using var failed = await Send(editor, HttpMethod.Post, url + "/transitions/close", close, key);
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            var previous = await editor.GetFromJsonAsync<JsonElement>(url);
            Assert.Equal(2, Revision(previous));
            Assert.Equal("inProgress", String(previous, "state"));
            Assert.DoesNotContain("Finished", previous.GetProperty("fields").GetRawText());
            Assert.Equal(2, (await editor.GetFromJsonAsync<JsonElement>(url + "/history")).GetArrayLength());
            Assert.Equal(0L, await NotificationCount(workspace, document));
            await using var receipt = new NpgsqlCommand("""
                                                        SELECT count(*) FROM document_receipts WHERE workspace_id = $1 AND request_id = $2
                                                        """, connection);
            receipt.Parameters.AddWithValue(workspace);
            receipt.Parameters.AddWithValue(key);
            Assert.Equal(0L, (long)(await receipt.ExecuteScalarAsync())!);
        }
        finally
        {
            await using var remove = new NpgsqlCommand("""
                                                       DROP TRIGGER reject_notification ON revision_notifications;
                                                       DROP FUNCTION reject_notification_for_test();
                                                       """, connection);
            await remove.ExecuteNonQueryAsync();
        }

        var retry = await Write(editor, HttpMethod.Post, url + "/transitions/close", close, HttpStatusCode.OK, key);
        Assert.Equal(3, Revision(retry));
        Assert.Equal(3, Revision(await receiver.NextNotification()));
        Assert.Equal(1L, await NotificationCount(workspace, document));
    }

    private async Task<long> NotificationCount(Guid workspace, Guid document)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var count = new NpgsqlCommand("""
                                                  SELECT count(*) FROM revision_notifications WHERE workspace_id = $1 AND document_id = $2
                                                  """, connection);
        count.Parameters.AddWithValue(workspace);
        count.Parameters.AddWithValue(document);
        return (long)(await count.ExecuteScalarAsync())!;
    }

    private async Task WaitForLateCheckReply(Guid checkId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(timeout.Token);
        await using var receipt = new NpgsqlCommand(
            "SELECT NOT EXISTS (SELECT 1 FROM transition_checks WHERE id = $1 AND lease_id IS NOT NULL)", connection);
        receipt.Parameters.AddWithValue(checkId);
        while (await receipt.ExecuteScalarAsync(timeout.Token) is not true)
            await Task.Delay(TimeSpan.FromMilliseconds(50), timeout.Token);
    }

    private static Task<JsonElement> Transition(HttpClient client, string url, string transition, int expectedRevision)
    {
        return Write(client, HttpMethod.Post, $"{url}/transitions/{transition}", new { expectedRevision },
            HttpStatusCode.OK);
    }

    private static async Task<JsonElement> WaitForAttempt(HttpClient client, string url, string status)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (true)
        {
            var result = await client.GetFromJsonAsync<JsonElement>(url, timeout.Token);
            var actual = String(result, "status");
            if (actual == status) return result;
            Assert.True(actual == "pending", $"Expected {status}, got {result.GetRawText()}");
            await Task.Delay(TimeSpan.FromMilliseconds(50), timeout.Token);
        }
    }
}
