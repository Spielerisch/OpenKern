using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using OpenKern.CrossCutting.Persistence;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task SynchronousStandbySurvivesPrimaryLossDuringSustainedAuthenticatedWrites()
    {
        const int writers = 3;
        const int documentsPerPhase = 8;
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = deadline.Token;
        await using var cluster = await PostgreSqlFailoverCluster.StartAsync(ct);
        var options = new DbContextOptionsBuilder<OpenKernDbContext>().UseNpgsql(cluster.SourceConnectionString)
            .Options;
        await using (var db = new OpenKernDbContext(options))
        {
            await db.Database.MigrateAsync(ct);
        }

        await cluster.EnableSynchronousStandbyAsync(ct);

        using var rsa = RSA.Create(2048);
        var issuer = new RsaSecurityKey(rsa) { KeyId = "failover-issuer" };
        var receiptSecret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        WorkspaceApiHost Host(string connection, bool deliver)
        {
            var host = new WorkspaceApiHost(connection, issuer, deliver);
            host.StartupSettings["DocumentWrites:ReceiptKey"] = receiptSecret;
            return host;
        }

        var journal = new ConcurrentBag<(string Subject, RecoveryWrite Write)>();
        var definition = Example("issue-tracker");
        definition["documentTypes"]!["issue"]!["creationNotifications"] = new JsonArray("issue-reporting");
        await using var receiver = await WorkflowReceiver.Start();
        Guid workspace;
        Guid acknowledged;
        await using (var setup = Host(cluster.SourceConnectionString, true))
        {
            workspace = await Activate(setup, definition, receiver);
            using var author = setup.As("setup", "issue-editors", "issue-delivery-readers");
            var seed = Create("Already acknowledged");
            acknowledged = (await seed.ExecuteAsync(author)).GetProperty("documentId").GetGuid();
            journal.Add(("setup", seed));
            var delivered = await receiver.NextNotification();
            Assert.Equal(acknowledged, delivered.GetProperty("documentId").GetGuid());
            await WaitForAcknowledgments(author, workspace, 1);
        }

        // Keep one application, its pools, and each writer's authenticated HTTP client alive through the outage.
        await using var running = Host(cluster.ClientConnectionString, false);
        using var observer = running.As("observer", "issue-editors", "issue-audit-readers", "issue-delivery-readers");
        var auditPath = $"/api/workspaces/{workspace}/history";
        var originalAudit = await observer.GetFromJsonAsync<JsonElement>(auditPath, ct);
        Assert.NotEmpty(originalAudit.EnumerateArray());

        // The source commits this create. Deliberately drop its reply before recording any receipt on the client.
        var lost = Create("Reply lost after commit");
        using (var response = await Send(observer, lost.Method, lost.Path, lost.Body, lost.Key))
        {
            Assert.Equal(lost.Status, response.StatusCode);
        }

        var subjects = Enumerable.Range(0, writers).Select(i => $"writer-{i}").ToArray();
        var sentinels = new Guid[writers];
        for (var i = 0; i < writers; i++)
        {
            using var writer = running.As(subjects[i], "issue-editors");
            var seed = Create($"Cutover document {i}");
            sentinels[i] = (await seed.ExecuteAsync(writer)).GetProperty("documentId").GetGuid();
            journal.Add((subjects[i], seed));
        }

        // Hold only the three cutover documents. Other creates and edits run normally. At loss we can
        // prove that all three PATCH requests have reached PostgreSQL and are waiting to write.
        var lockSession = new NpgsqlConnectionStringBuilder(cluster.SourceConnectionString) { Pooling = false };
        await using var blocker = new NpgsqlConnection(lockSession.ConnectionString);
        await blocker.OpenAsync(ct);
        await using (var acquire = new NpgsqlCommand(
                         "SELECT document_id FROM documents WHERE workspace_id = $1 AND document_id = ANY($2) FOR UPDATE",
                         blocker))
        {
            // Keep this transaction open on its session until the primary is killed.
            await using var begin = new NpgsqlCommand("BEGIN", blocker);
            await begin.ExecuteNonQueryAsync(ct);
            acquire.Parameters.AddWithValue(workspace);
            acquire.Parameters.AddWithValue(sentinels);
            await using var rows = await acquire.ExecuteReaderAsync(ct);
            var count = 0;
            while (await rows.ReadAsync(ct)) count++;
            Assert.Equal(writers, count);
        }

        await using var independent = await ContinuousFailoverWriter.StartAsync(running, ct);
        var failures = Enumerable.Range(0, writers).Select(_ => new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var sent = Enumerable.Range(0, writers).Select(_ => new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var sourceLost = false;
        var writerFailure = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lanes = subjects.Select(async (_, i) =>
        {
            try
            {
                await RunLane(i);
            }
            catch (Exception ex)
            {
                writerFailure.TrySetResult(ex);
                throw;
            }
        }).ToArray();
        var allWrites = Task.WhenAll(lanes);
        try
        {
            await AwaitProgress(Task.WhenAll(sent.Select(s => s.Task)).WaitAsync(TimeSpan.FromSeconds(35), ct));
            await AwaitProgress(WaitForBlockedWrites(cluster.SourceConnectionString, blocker.ProcessID, writers, ct));
            var before = await RecoveryEvidence.CaptureAsync(cluster.SourceConnectionString, workspace, ct);
            Assert.Equal(2 + writers + 2 * writers * documentsPerPhase, before.Receipts.Length);
            Assert.Equal(JsonValueKind.Undefined, lost.Receipt.ValueKind);
            Assert.Contains(before.Receipts, row => row.GetProperty("request_id").GetGuid() == lost.Key);
            await independent.WaitForNextCommitAsync(ct);
            Volatile.Write(ref sourceLost, true);
            await cluster.CrashPrimaryAsync(ct);
            // Each writer must have actually observed a failed call and must keep trying with the same key.
            await AwaitProgress(Task.WhenAll(failures.Select(f => f.Task)).WaitAsync(TimeSpan.FromSeconds(30), ct));
            before.AssertSame(await RecoveryEvidence.CaptureAsync(cluster.StandbyConnectionString, workspace, ct));
            await independent.AssertStandbyAsync(cluster.StandbyConnectionString, ct);
            var promoted = await cluster.PromoteAsync(ct);
            await independent.ResumeAndVerifyAsync(running, promoted, ct);
            await allWrites.WaitAsync(ct);

            await lost.ExecuteAsync(observer);
            journal.Add(("observer", lost));
            var recovered = await RecoveryEvidence.CaptureAsync(promoted, workspace, ct);
            before.AssertRetainedAfterWrites(recovered);
            recovered.AssertIssueWrites(journal);
            Assert.Equal(2 + writers * (2 * documentsPerPhase + 1), recovered.Documents.Length);
            Assert.Equal(2 + writers * (4 * documentsPerPhase + 2), recovered.Receipts.Length);
            Assert.True(JsonElement.DeepEquals(originalAudit,
                await observer.GetFromJsonAsync<JsonElement>(auditPath, ct)));
            foreach (var commands in journal.ToLookup(entry => entry.Subject, entry => entry.Write))
            {
                using var client = running.As(commands.Key, "issue-editors");
                foreach (var command in commands) await command.ReplayAsync(client);
            }

            foreach (var document in recovered.Documents)
            {
                var id = document.GetProperty("document_id").GetGuid();
                var url = DocumentUrl(workspace, id);
                var current = await observer.GetFromJsonAsync<JsonElement>(url, ct);
                Assert.Equal(Revision(document), Revision(current));
                Assert.True(JsonElement.DeepEquals(document.GetProperty("fields"), current.GetProperty("fields")));
                var history = await observer.GetFromJsonAsync<JsonElement>(url + "/history", ct);
                Assert.Equal(Enumerable.Range(1, (int)Revision(document)).Select(i => (long)i),
                    history.EnumerateArray().Select(Revision));
            }

            // Replaying every acknowledged operation must produce no additional writes, audit entries, or notifications.
            recovered.AssertSame(await RecoveryEvidence.CaptureAsync(promoted, workspace, ct));
            var pending = recovered.Notifications
                .Where(n => n.GetProperty("acknowledged_at").ValueKind == JsonValueKind.Null)
                .Select(n => n.GetProperty("document_id").GetGuid()).ToHashSet();
            Assert.Equal(acknowledged, Assert.Single(recovered.Notifications, n =>
                n.GetProperty("acknowledged_at").ValueKind != JsonValueKind.Null).GetProperty("document_id").GetGuid());
            Assert.All(recovered.Notifications, n =>
            {
                Assert.Equal(1, Revision(n));
                Assert.Equal("issue-reporting", String(n, "destination"));
            });
            Assert.Equal(recovered.Documents.Length, recovered.Notifications.Length);
            Assert.Equal(
                recovered.Documents.Select(d => d.GetProperty("document_id").GetGuid()).Where(id => id != acknowledged)
                    .Order(),
                pending.Order());

            await using var delivery = Host(promoted, true);
            delivery.StartupSettings[$"Destinations:{workspace}:issue-reporting:Endpoint"] =
                receiver.BaseAddress + "/notify";
            using var reader = delivery.As("reporting", "issue-delivery-readers");
            while (pending.Count > 0)
            {
                var received = await receiver.NextNotification();
                Assert.Equal(1, Revision(received));
                Assert.True(pending.Remove(received.GetProperty("documentId").GetGuid()),
                    "Unexpected or duplicate webhook.");
            }

            await WaitForAcknowledgments(reader, workspace, recovered.Notifications.Length);
            recovered.AssertDelivered(await RecoveryEvidence.CaptureAsync(promoted, workspace, ct));
        }
        finally
        {
            await deadline.CancelAsync();
            // Drain outstanding requests before disposing the application or the databases on a failed assertion.
            try
            {
                await allWrites;
            }
            catch when (!allWrites.IsCompletedSuccessfully)
            {
            }
        }

        RecoveryWrite Create(string title)
        {
            return new RecoveryWrite(HttpMethod.Post, DocumentsUrl(workspace),
                new { typeId = "issue", fields = new { title } }, HttpStatusCode.Created);
        }

        RecoveryWrite Edit(Guid id, string title)
        {
            return new RecoveryWrite(HttpMethod.Patch, DocumentUrl(workspace, id),
                new { expectedRevision = 1, fields = new { title } }, HttpStatusCode.OK);
        }

        async Task AwaitProgress(Task boundary)
        {
            if (await Task.WhenAny(writerFailure.Task, boundary) == writerFailure.Task)
                ExceptionDispatchInfo.Throw(await writerFailure.Task);
            await boundary;
        }

        async Task RunLane(int index)
        {
            var subject = subjects[index];
            using var client = running.As(subject, "issue-editors");
            await WriteDocuments(client, "source");
            await Submit(client, Edit(sentinels[index], $"Interrupted edit {index}"), true);
            await WriteDocuments(client, "promoted");

            async Task WriteDocuments(HttpClient writer, string phase)
            {
                for (var n = 0; n < documentsPerPhase; n++)
                {
                    var title = $"{phase} {subject} {n}";
                    var created = await Submit(writer, Create(title));
                    await Submit(writer, Edit(created.GetProperty("documentId").GetGuid(), title + " edited"));
                    await Task.Delay(350, ct);
                }
            }

            async Task<JsonElement> Submit(HttpClient writer, RecoveryWrite command, bool atCutover = false)
            {
                var receipt = await SendRecoveryWriteAsync(writer, command,
                    () => atCutover && Volatile.Read(ref sourceLost), ct,
                    atCutover ? () => sent[index].TrySetResult() : null,
                    atCutover ? () => failures[index].TrySetResult() : null);
                journal.Add((subject, command));
                return receipt;
            }
        }
    }

    private static bool IsInterruptedDatabaseRequest(Exception error)
    {
        if (error is AggregateException aggregate)
            return aggregate.Flatten().InnerExceptions.Any(IsInterruptedDatabaseRequest);
        return error is NpgsqlException or IOException or SocketException or HttpRequestException ||
               (error.InnerException is not null && IsInterruptedDatabaseRequest(error.InnerException));
    }

    private static async Task WaitForBlockedWrites(string connection, int blockerPid, int expected,
        CancellationToken ct)
    {
        await using var observer = new NpgsqlConnection(connection);
        await observer.OpenAsync(ct);
        // Include writers waiting behind a workspace lock held by a writer blocked on the sentinel row.
        await using var command = new NpgsqlCommand("""
                                                    WITH RECURSIVE blocked(pid) AS (
                                                        SELECT pid FROM pg_stat_activity WHERE $1 = ANY(pg_blocking_pids(pid))
                                                        UNION
                                                        SELECT s.pid FROM pg_stat_activity s JOIN blocked b ON b.pid = ANY(pg_blocking_pids(s.pid))
                                                    )
                                                    SELECT count(*)::int FROM blocked
                                                    """, observer);
        command.Parameters.AddWithValue(blockerPid);
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(35))
        {
            if ((int)(await command.ExecuteScalarAsync(ct))! == expected) return;
            await Task.Delay(50, ct);
        }

        throw new TimeoutException($"PostgreSQL did not report {expected} in-flight blocked writers.");
    }
}