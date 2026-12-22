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
    public async Task SkippingDuringAnAutomaticRetryReleasesTheSuccessorAndIgnoresALateAcknowledgment()
    {
        await using var receiver = await WorkflowReceiver.Start(true);
        await using var host = fixture.OpenHost();
        var definition = Example("issue-tracker");
        var issue = definition["documentTypes"]!["issue"]!;
        issue["creationNotifications"] = new JsonArray("issue-reporting");
        issue["workflow"]!["transitions"]!["start"]!["notifications"] = new JsonArray("issue-reporting");
        var workspace = await Activate(host, definition, receiver);
        using var editor = host.As("editor", "issue-editors");
        using var operations = host.As("operator", "issue-delivery-readers", "issue-delivery-skippers",
            "issue-delivery-retriers");
        var id = await CreateIssue(editor, workspace, "Notify twice");
        await Transition(editor, DocumentUrl(workspace, id), "start", 1);
        var failed = await receiver.NextNotificationRequest();
        failed.Response.SetResult(503);
        var retry = await receiver.NextNotificationRequest();
        Assert.Equal(1, Revision(retry.Envelope));
        var deliveries = $"/api/workspaces/{workspace}/deliveries";
        var failures = await operations.GetFromJsonAsync<JsonElement>(deliveries + "?failedOnly=true");
        var failedId = Assert.Single(failures.EnumerateArray()).GetProperty("id").GetGuid();
        var entry = $"{deliveries}/{failedId}";
        var reason = new { reason = "Reconciled at the receiver" };
        await Error(await operations.PostAsJsonAsync(entry + "/retry", reason), HttpStatusCode.Conflict,
            "delivery_in_progress");
        await Write(operations, HttpMethod.Post, entry + "/skip", reason, HttpStatusCode.OK);
        var successor = await receiver.NextNotificationRequest();
        Assert.Equal(2, Revision(successor.Envelope));
        // Occupy the other worker lane with the successor. Delivering another issue proves the late reply was processed.
        var independent = await CreateIssue(editor, workspace, "Independent delivery");
        retry.Response.SetResult(204);
        var independentDelivery = await receiver.NextNotificationRequest();
        Assert.Equal(independent, independentDelivery.Envelope.GetProperty("documentId").GetGuid());
        var rows = await operations.GetFromJsonAsync<JsonElement>(deliveries);
        var skipped = Assert.Single(rows.EnumerateArray(), row => row.GetProperty("id").GetGuid() == failedId);
        Assert.Equal("skipped", String(skipped, "status"));
        Assert.Equal(JsonValueKind.Null, skipped.GetProperty("acknowledgedAt").ValueKind);
        successor.Response.SetResult(204);
        independentDelivery.Response.SetResult(204);
    }

    [Fact]
    public async Task RestartedWorkerRetriesEarlierRevisionBeforeDeliveringItsSuccessor()
    {
        var definition = Example("issue-tracker");
        var issue = definition["documentTypes"]!["issue"]!;
        issue["creationNotifications"] = new JsonArray("issue-reporting");
        issue["workflow"]!["transitions"]!["start"]!["notifications"] = new JsonArray("issue-reporting");
        Guid workspace;
        Guid firstDocument;
        await using (var host = fixture.OpenHost(false))
        {
            workspace = await Activate(host, definition);
            using var editor = host.As("lukas", "issue-editors");
            firstDocument = await CreateIssue(editor, workspace, "First issue");
            await Transition(editor, DocumentUrl(workspace, firstDocument), "start", 1);
            Assert.Equal(2L, await NotificationCount(workspace, firstDocument));
        }

        await using var receiver = await WorkflowReceiver.Start(true);
        await using var restarted = fixture.OpenHost();
        var config = restarted.Services.GetRequiredService<IConfiguration>();
        config[$"Destinations:{workspace}:issue-reporting:Endpoint"] = receiver.BaseAddress + "/notify";
        using var author = restarted.As("lukas", "issue-editors");
        var first = await receiver.NextNotificationRequest();
        Assert.Equal(firstDocument, first.Envelope.GetProperty("documentId").GetGuid());
        Assert.Equal(1, Revision(first.Envelope));

        // Two delivery lanes are active. The second lane can deliver another document while the first awaits a reply.
        var secondDocument = await CreateIssue(author, workspace, "Independent issue");
        var independent = await receiver.NextNotificationRequest();
        Assert.Equal(secondDocument, independent.Envelope.GetProperty("documentId").GetGuid());
        independent.Response.SetResult(204);
        first.Response.SetResult(503);

        var retry = await receiver.NextNotificationRequest();
        Assert.Equal(firstDocument, retry.Envelope.GetProperty("documentId").GetGuid());
        Assert.Equal(1, Revision(retry.Envelope));
        retry.Response.SetResult(204);
        var next = await receiver.NextNotificationRequest();
        Assert.Equal(firstDocument, next.Envelope.GetProperty("documentId").GetGuid());
        Assert.Equal(2, Revision(next.Envelope));
        next.Response.SetResult(204);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(timeout.Token);
        await using var acknowledgments = new NpgsqlCommand("""
                                                            SELECT count(*) FROM revision_notifications WHERE workspace_id = $1 AND acknowledged_at IS NOT NULL
                                                            """, connection);
        acknowledgments.Parameters.AddWithValue(workspace);
        while ((long)(await acknowledgments.ExecuteScalarAsync(timeout.Token))! != 3)
            await Task.Delay(TimeSpan.FromMilliseconds(50), timeout.Token);
    }
}