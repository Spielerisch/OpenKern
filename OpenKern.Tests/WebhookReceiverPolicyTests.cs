using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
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
    [InlineData(null)]
    [InlineData("fixture-token")]
    public async Task WebhookReadinessRequiresHttpsForRemoteEndpoints(string? token)
    {
        await using var host = fixture.OpenHost(false);
        var workspace = await Activate(host, Example("issue-tracker"));
        using var admin = host.As("admin", "issue-admins");
        var config = host.Services.GetRequiredService<IConfiguration>();
        var direct = $"Destinations:{workspace}:issue-review:";
        config[direct + "Endpoint"] = "http://receiver.example.test/check";
        config[direct + "BearerToken"] = token;
        var definition = Example("issue-tracker");
        var path = ProposalPath(workspace, await StageMigration(admin, workspace, definition));
        var preview = await admin.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("issue-review",
            Assert.Single(preview.GetProperty("missingDestinations").EnumerateArray()).GetString());
        await Error(await admin.PostAsJsonAsync(path + "/apply", new { }), HttpStatusCode.Conflict, "proposal_blocked");

        var profile = $"DestinationTargets:{workspace}:remote:";
        config[profile + "Endpoint"] = "http://receiver.example.test/check";
        config[profile + "BearerToken"] = token;
        var bindings = $"/api/workspaces/{workspace}/destinations";
        var command = new { name = "issue-review", targetProfile = "remote" };
        await Error(await admin.PutAsJsonAsync(bindings, command), HttpStatusCode.UnprocessableEntity,
            "invalid_binding");
        config[profile + "Endpoint"] = "https://receiver.example.test/check";
        await Write(admin, HttpMethod.Put, bindings, command, HttpStatusCode.OK);
        Assert.True((await admin.GetFromJsonAsync<JsonElement>(path)).GetProperty("ready").GetBoolean());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnInPlaceCheckReceiverChangeDiscardsTheOriginalDecision(bool accept)
    {
        await using var receiver = await WorkflowReceiver.Start();
        await using var host = fixture.OpenHost();
        var workspace = await Activate(host, Example("issue-tracker"), receiver);
        var config = host.Services.GetRequiredService<IConfiguration>();
        var binding = $"Destinations:{workspace}:issue-review:";
        using var author = host.As("author", "issue-editors");
        using var previous = host.As("purchasing", "issue-services");
        using var replacement = host.As("new-checker", "issue-services");
        var document = DocumentUrl(workspace, await CreateIssue(author, workspace, "Receiver change"));
        await Transition(author, document, "start", 1);
        var staged = await Write(author, HttpMethod.Post, document + "/transitions/close",
            new { expectedRevision = 2, fields = new { resolution = "Complete" } }, HttpStatusCode.Accepted);
        var request = await receiver.NextCheck();
        var check = $"/api/workspaces/{workspace}/checks/{request.Id}";
        config[binding + "ReceiverSubject"] = "new-checker";
        await Error(await previous.GetAsync(check), HttpStatusCode.Forbidden);
        (await replacement.GetAsync(check)).EnsureSuccessStatusCode();
        request.Response.SetResult(new WorkflowReceiver.Reply(200, accept));
        var retry = await receiver.NextCheck();
        Assert.Equal(request.Id, retry.Id);
        Assert.Equal(2, Revision(await author.GetFromJsonAsync<JsonElement>(document)));
        retry.Response.SetResult(new WorkflowReceiver.Reply(200, true));
        await WaitForAttempt(author, document + "/attempts/" + staged.GetProperty("attemptId").GetGuid(), "accepted");
    }

    [Theory]
    [InlineData(204)]
    [InlineData(503)]
    public async Task AnInPlaceNotificationProfileChangeRequiresReceiptFromTheReplacement(int obsoleteResponse)
    {
        await using var old = await WorkflowReceiver.Start(true);
        await using var next = await WorkflowReceiver.Start(true);
        await using var host = fixture.OpenHost();
        var definition = Example("issue-tracker");
        definition["documentTypes"]!["issue"]!["creationNotifications"] = new JsonArray("issue-reporting");
        var workspace = await Activate(host, definition, old);
        using var editor = host.As("owner", "issue-admins", "issue-editors", "issue-delivery-readers");
        var config = host.Services.GetRequiredService<IConfiguration>();
        var profile = $"DestinationTargets:{workspace}:accounting:Endpoint";
        config[profile] = old.BaseAddress + "/notify";
        await Write(editor, HttpMethod.Put, $"/api/workspaces/{workspace}/destinations",
            new { name = "issue-reporting", targetProfile = "accounting" }, HttpStatusCode.OK);
        var document = await CreateIssue(editor, workspace, "Notice");
        var first = await old.NextNotificationRequest();
        config[profile] = next.BaseAddress + "/notify";
        first.Response.SetResult(obsoleteResponse);
        var retry = await next.NextNotificationRequest();
        Assert.True(JsonElement.DeepEquals(first.Envelope, retry.Envelope));
        Assert.Equal(document, retry.Envelope.GetProperty("documentId").GetGuid());
        var deliveries = $"/api/workspaces/{workspace}/deliveries";
        var pending = Assert.Single((await editor.GetFromJsonAsync<JsonElement>(deliveries)).EnumerateArray());
        Assert.Equal("pending", String(pending, "status"));
        retry.Response.SetResult(204);
        await WaitForDelivery(editor, deliveries, pending.GetProperty("id").GetGuid(), "acknowledged");
    }

    [Theory]
    [InlineData("credential")]
    [InlineData("legacy")]
    [InlineData("v1")]
    [InlineData("unchanged")]
    public async Task APartialApprovalSurvivesRestartOnlyForItsCurrentReceiver(string change)
    {
        await using var review = await WorkflowReceiver.Start();
        await using var finance = await WorkflowReceiver.Start();
        var definition = Example("issue-tracker");
        definition["documentTypes"]!["issue"]!["workflow"]!["transitions"]!["close"]!["checks"] =
            new JsonArray("issue-review", "inventory-service");
        Guid workspace, document, checkId, attemptId;
        await using (var setup = fixture.OpenHost())
        {
            setup.DeliveryRetrySeconds = 3;
            var config = setup.Services.GetRequiredService<IConfiguration>();
            config["DocumentWrites:ReceiptKey"] = "";
            workspace = await Activate(setup, definition, review);
            config[$"Destinations:{workspace}:issue-review:BearerToken"] = "fixture-before";
            config[$"Destinations:{workspace}:inventory-service:Endpoint"] = finance.BaseAddress + "/check";
            using var author = setup.As("author", "issue-editors");
            document = await CreateIssue(author, workspace, "Two approvals");
            var path = DocumentUrl(workspace, document);
            await Transition(author, path, "start", 1);
            var staged = await Write(author, HttpMethod.Post, path + "/transitions/close",
                new { expectedRevision = 2, fields = new { resolution = "Complete" } }, HttpStatusCode.Accepted);
            attemptId = staged.GetProperty("attemptId").GetGuid();
            var answered = await Task.WhenAll(AnswerAndWait(review, 200), AnswerAndWait(finance, 503));
            checkId = answered[0];
        }

        if (change is "legacy" or "v1")
        {
            await using var db = new NpgsqlConnection(fixture.ConnectionString);
            await db.OpenAsync();
            byte[]? evidence = null;
            if (change == "v1")
            {
                // This earlier format recorded the same approval for an empty response and an explicit yes.
                await using var key = new NpgsqlCommand("SELECT delivery_key FROM workspaces WHERE id = $1", db);
                key.Parameters.AddWithValue(workspace);
                var input = JsonSerializer.SerializeToUtf8Bytes(new object?[]
                {
                    "OpenKern/check-approval/v1", checkId, attemptId, "issue-review",
                    review.BaseAddress + "/check", null, "purchasing", "fixture-before"
                });
                evidence = HMACSHA256.HashData(Assert.IsType<byte[]>(await key.ExecuteScalarAsync()), input);
            }
            await using var legacy = new NpgsqlCommand(
                "UPDATE transition_checks SET accepted_receiver = $2 WHERE id = $1 AND accepted AND octet_length(accepted_receiver) = 32",
                db);
            legacy.Parameters.AddWithValue(checkId);
            legacy.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Bytea, (object?)evidence ?? DBNull.Value);
            Assert.Equal(1, await legacy.ExecuteNonQueryAsync());
        }

        await using var restarted = fixture.OpenHost();
        var prefix = $"Destinations:{workspace}:";
        restarted.StartupSettings[prefix + "issue-review:Endpoint"] = review.BaseAddress + "/check";
        restarted.StartupSettings[prefix + "issue-review:ReceiverSubject"] = "purchasing";
        restarted.StartupSettings[prefix + "issue-review:BearerToken"] =
            change == "credential" ? "fixture-after" : "fixture-before";
        restarted.StartupSettings[prefix + "inventory-service:Endpoint"] = finance.BaseAddress + "/check";
        restarted.StartupSettings[prefix + "issue-reporting:Endpoint"] = review.BaseAddress + "/notify";
        restarted.Services.GetRequiredService<IConfiguration>()["DocumentWrites:ReceiptKey"] = "";
        var final = await finance.NextCheck();
        final.Response.SetResult(new WorkflowReceiver.Reply(200, true));
        if (change != "unchanged")
        {
            var refreshed = await review.NextCheck();
            Assert.Equal(checkId, refreshed.Id);
            using var reader = restarted.As("reader", "issue-editors");
            Assert.Equal(2, Revision(await reader.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, document))));
            refreshed.Response.SetResult(new WorkflowReceiver.Reply(200, true));
        }

        Assert.Equal(3, Revision(await review.NextNotification()));
        Assert.Equal(1L, await NotificationCount(workspace, document));

        async Task<Guid> AnswerAndWait(WorkflowReceiver receiver, int status)
        {
            var request = await receiver.NextCheck();
            request.Response.SetResult(new WorkflowReceiver.Reply(status, status == 200 ? true : null));
            await WaitForLateCheckReply(request.Id);
            return request.Id;
        }
    }
}
