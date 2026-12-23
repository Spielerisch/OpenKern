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
    [Fact]
    public async Task RebindingACheckInvalidatesTheOldReceiverAndItsInFlightApproval()
    {
        await using var oldReceiver = await WorkflowReceiver.Start();
        await using var replacement = await WorkflowReceiver.Start();
        await using var host = fixture.OpenHost();
        var workspace = await Activate(host, Example("issue-tracker"), oldReceiver);
        var config = host.Services.GetRequiredService<IConfiguration>();
        var target = $"DestinationTargets:{workspace}:replacement:";
        config[target + "Endpoint"] = replacement.BaseAddress + "/check";
        config[target + "ReceiverSubject"] = "replacement";
        config[target + "ReceiverIssuer"] = WorkspaceApiHost.Issuer;
        using var author = host.As("author", "issue-editors");
        using var manager = host.As("manager", "issue-destination-managers");
        using var original = host.As("purchasing", "issue-services");
        using var newCaller = host.As("replacement", "issue-services");

        async Task<string> QueueCheck(HttpClient client, string title)
        {
            var id = await CreateIssue(client, workspace, title);
            var path = DocumentUrl(workspace, id);
            await Transition(client, path, "start", 1);
            var pending = await Write(client, HttpMethod.Post, path + "/transitions/close",
                new { expectedRevision = 2, fields = new { resolution = "ready" } }, HttpStatusCode.Accepted);
            return path + "/attempts/" + pending.GetProperty("attemptId").GetGuid();
        }

        var attempt = await QueueCheck(author, "First issue");
        var obsolete = await oldReceiver.NextCheck();
        var check = $"/api/workspaces/{workspace}/checks/{obsolete.Id}";
        using var previousAccess = await original.GetAsync(check);
        Assert.Equal(HttpStatusCode.OK, previousAccess.StatusCode);
        await Error(await newCaller.GetAsync(check), HttpStatusCode.Forbidden);
        await Write(manager, HttpMethod.Put, $"/api/workspaces/{workspace}/destinations",
            new { name = "issue-review", targetProfile = "replacement" }, HttpStatusCode.OK);
        await Error(await original.GetAsync(check), HttpStatusCode.Forbidden);
        using var currentAccess = await newCaller.GetAsync(check);
        Assert.Equal(HttpStatusCode.OK, currentAccess.StatusCode);
        var current = await replacement.NextCheck();
        Assert.Equal(obsolete.Id, current.Id);
        var otherAttempt = await QueueCheck(author, "Second issue");
        obsolete.Response.SetResult(new WorkflowReceiver.Reply(200, true));
        // Both worker lanes were occupied. Seeing the other issue proves the obsolete reply has been handled.
        var other = await replacement.NextCheck();
        Assert.NotEqual(current.Id, other.Id);
        Assert.Equal("pending", String(await author.GetFromJsonAsync<JsonElement>(attempt), "status"));
        current.Response.SetResult(new WorkflowReceiver.Reply(200, false, "Review again"));
        other.Response.SetResult(new WorkflowReceiver.Reply(200, false));
        await WaitForAttempt(author, attempt, "declined");
        await WaitForAttempt(author, otherAttempt, "declined");
    }

    [Fact]
    public async Task NamedBindingAndAuditedInterventionsReleaseTheNextNotificationAfterRestart()
    {
        const string destination = "managed-notifications";
        const string profile = "external-accounting";
        const string receiverToken = "local-test-destination-token";
        await using var receiver = await WorkflowReceiver.Start(true);

        void ConfigureTarget(WorkspaceApiHost host, Guid workspace)
        {
            var configuration = host.Services.GetRequiredService<IConfiguration>();
            var prefix = $"DestinationTargets:{workspace}:{profile}:";
            configuration[prefix + "Endpoint"] = receiver.BaseAddress + "/notify";
            configuration[prefix + "BearerToken"] = receiverToken;
        }

        Guid workspace, issue;
        await using (var setup = fixture.OpenHost(false))
        {
            var definition = Example("issue-tracker");
            definition["roles"]!["designer"] =
                JsonNode.Parse("""{"workspaceActions":["readDefinition","editDefinition"]}""");
            definition["claimMappings"]!.AsArray()
                .Add(JsonNode.Parse("""{"claim":"groups","value":"designers","role":"designer"}"""));
            workspace = await Activate(setup, definition);
            ConfigureTarget(setup, workspace);
            using var designer = setup.As("designer", "designers");
            using var manager = setup.As("operator", "issue-destination-managers");
            using var admin = setup.As("admin", "issue-admins");
            using var author = setup.As("author", "issue-editors");
            var issueType = definition["documentTypes"]!["issue"]!;
            issueType["creationNotifications"] = new JsonArray(destination);
            issueType["workflow"]!["transitions"]!["start"]!["notifications"] = new JsonArray(destination);
            var proposal = ProposalPath(workspace, await StageMigration(designer, workspace, definition));
            var before = await designer.GetFromJsonAsync<JsonElement>(proposal);
            Assert.Contains(before.GetProperty("missingDestinations").EnumerateArray(),
                name => name.GetString() == destination);
            var bindings = $"/api/workspaces/{workspace}/destinations";
            var input = new { name = destination, targetProfile = profile };
            await Error(await designer.PutAsJsonAsync(bindings, input), HttpStatusCode.Forbidden);
            await Error(await manager.PutAsJsonAsync(bindings, new { name = destination, targetProfile = "missing" }),
                HttpStatusCode.UnprocessableEntity);
            await Write(manager, HttpMethod.Put, bindings, input, HttpStatusCode.OK);
            await Write(manager, HttpMethod.Put, bindings, input, HttpStatusCode.OK);
            var after = await designer.GetFromJsonAsync<JsonElement>(proposal);
            Assert.True(after.GetProperty("ready").GetBoolean());
            Assert.DoesNotContain(profile, after.GetRawText());
            Assert.DoesNotContain(receiverToken, after.GetRawText());
            await Write(admin, HttpMethod.Post, proposal + "/apply", new { }, HttpStatusCode.OK);
            issue = await CreateIssue(author, workspace, "Business contents");
            await Transition(author, DocumentUrl(workspace, issue), "start", 1);
        }

        Guid failedId;
        await using (var worker = fixture.OpenHost())
        {
            worker.DeliveryRetrySeconds = 60;
            ConfigureTarget(worker, workspace);
            using var read = worker.As("diagnostics", "issue-delivery-readers");
            using var retry = worker.As("recovery", "issue-delivery-retriers");
            using var skip = worker.As("supervisor", "issue-delivery-skippers");
            using var manager = worker.As("manager", "issue-destination-managers");
            var first = await receiver.NextNotificationRequest();
            Assert.Equal(issue, first.Envelope.GetProperty("documentId").GetGuid());
            Assert.Equal(1, Revision(first.Envelope));
            Assert.Equal(new[] { "documentId", "revision" },
                first.Envelope.EnumerateObject().Select(p => p.Name).Order().ToArray());
            var deliveries = $"/api/workspaces/{workspace}/deliveries";
            await Error(await manager.GetAsync(deliveries), HttpStatusCode.Forbidden);
            var queued = await read.GetFromJsonAsync<JsonElement>(deliveries);
            Assert.Equal(2, queued.GetArrayLength());
            Assert.DoesNotContain("Business contents", queued.GetRawText());
            var failed = queued.EnumerateArray().Single(r => Revision(r) == 1);
            failedId = failed.GetProperty("id").GetGuid();
            var command = $"{deliveries}/{failedId}";
            var reason = new { reason = "Receiver was restarted" };
            await Error(await skip.PostAsJsonAsync(command + "/retry", reason), HttpStatusCode.Forbidden);
            await Error(await retry.PostAsJsonAsync(command + "/skip", reason), HttpStatusCode.Forbidden);
            await Error(await skip.PostAsJsonAsync(command + "/skip", reason), HttpStatusCode.Conflict,
                "delivery_not_failed");
            first.Response.SetResult(503);
            await WaitForDelivery(read, deliveries, failedId, "failed");
            var retried = await Write(retry, HttpMethod.Post, command + "/retry", reason, HttpStatusCode.OK);
            Assert.Equal("pending", String(retried, "status"));
            var again = await receiver.NextNotificationRequest();
            Assert.Equal(1, Revision(again.Envelope));
            again.Response.SetResult(503);
            await WaitForDelivery(read, deliveries, failedId, "failed");
            await Error(await skip.PostAsJsonAsync(command + "/skip", new { reason = " " }),
                HttpStatusCode.UnprocessableEntity);
            var skipped = await Write(skip, HttpMethod.Post, command + "/skip",
                new { reason = "Handled by the receiver" }, HttpStatusCode.OK);
            Assert.Equal("skipped", String(skipped, "status"));
            Assert.Equal(JsonValueKind.Null, skipped.GetProperty("acknowledgedAt").ValueKind);
            var next = await receiver.NextNotificationRequest();
            Assert.Equal(2, Revision(next.Envelope));
            next.Response.SetResult(204);
            var successor = queued.EnumerateArray().Single(r => Revision(r) == 2);
            await WaitForDelivery(read, deliveries, successor.GetProperty("id").GetGuid(), "acknowledged");
        }

        await using var restarted = fixture.OpenHost(false);
        ConfigureTarget(restarted, workspace);
        using var audit = restarted.As("auditor", "issue-audit-readers");
        var auditPath = $"/api/workspaces/{workspace}/history";
        using var operatorWithoutAudit =
            restarted.As("diagnostics", "issue-delivery-readers", "issue-delivery-skippers");
        await Error(await operatorWithoutAudit.GetAsync(auditPath), HttpStatusCode.Forbidden);
        await Error(await audit.GetAsync(DocumentUrl(workspace, issue)), HttpStatusCode.Forbidden);
        var entries = await audit.GetFromJsonAsync<JsonElement>(auditPath);
        Assert.DoesNotContain(receiverToken, entries.GetRawText());
        Assert.DoesNotContain(receiver.BaseAddress, entries.GetRawText());
        Assert.DoesNotContain("Business contents", entries.GetRawText());
        Assert.Single(entries.EnumerateArray(), e => String(e, "action") == "destination_bound");
        foreach (var (action, actor, reason) in new[]
                 {
                     ("notification_skipped", "supervisor", "Handled by the receiver"),
                     ("notification_retry_requested", "recovery", "Receiver was restarted")
                 })
        {
            var entry = Assert.Single(entries.EnumerateArray(), e => String(e, "action") == action);
            Assert.Equal(actor, String(entry, "actorSubject"));
            Assert.Equal(issue, entry.GetProperty("documentId").GetGuid());
            var details = entry.GetProperty("delivery");
            Assert.Equal(failedId, details.GetProperty("deliveryId").GetGuid());
            Assert.Equal(destination, String(details, "destination"));
            Assert.Equal(1, Revision(details));
            Assert.Equal(reason, String(details, "reason"));
        }

        await using var db = new NpgsqlConnection(fixture.ConnectionString);
        await db.OpenAsync();
        await using var sql = new NpgsqlCommand("""
                                                SELECT count(*) FILTER (WHERE skipped_at IS NOT NULL AND acknowledged_at IS NULL),
                                                       count(*) FILTER (WHERE skipped_at IS NULL AND acknowledged_at IS NOT NULL)
                                                FROM revision_notifications WHERE workspace_id=$1 AND document_id=$2
                                                """, db);
        sql.Parameters.AddWithValue(workspace);
        sql.Parameters.AddWithValue(issue);
        await using var rows = await sql.ExecuteReaderAsync();
        Assert.True(await rows.ReadAsync());
        Assert.Equal(1L, rows.GetInt64(0));
        Assert.Equal(1L, rows.GetInt64(1));
    }

    private static async Task WaitForDelivery(HttpClient caller, string path, Guid id, string status)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (true)
        {
            var rows = await caller.GetFromJsonAsync<JsonElement>(path, timeout.Token);
            if (rows.EnumerateArray()
                .Any(n => n.GetProperty("id").GetGuid() == id && String(n, "status") == status)) return;
            await Task.Delay(30, timeout.Token);
        }
    }
}