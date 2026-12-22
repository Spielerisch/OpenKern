using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using OpenKern.CrossCutting.Persistence;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Theory]
    [InlineData("failover")]
    [InlineData("point-in-time")]
    public async Task PhysicalRecoveryCompletesTheOriginalPendingWorkflowCheck(string recovery)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = deadline.Token;
        await using PostgreSqlRecoveryPair cluster = recovery == "failover"
            ? await PostgreSqlFailoverCluster.StartAsync(ct)
            : await PostgreSqlPointInTimeCluster.StartAsync(ct);
        var source = cluster.SourceConnectionString;
        var options = new DbContextOptionsBuilder<OpenKernDbContext>().UseNpgsql(source).Options;
        await using (var db = new OpenKernDbContext(options))
        {
            await db.Database.MigrateAsync(ct);
        }

        using var rsa = RSA.Create(2048);
        var issuer = new RsaSecurityKey(rsa) { KeyId = "pending-check-drill" };
        var receiptKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        await using var receiver = await WorkflowReceiver.Start();

        WorkspaceApiHost Host(string connection, bool deliver, Guid? workspaceId = null)
        {
            var host = new WorkspaceApiHost(connection, issuer, deliver);
            host.StartupSettings["DocumentWrites:ReceiptKey"] = receiptKey;
            if (workspaceId is { } id)
            {
                var prefix = $"Destinations:{id}:";
                host.StartupSettings[prefix + "issue-review:Endpoint"] = receiver.BaseAddress + "/check";
                host.StartupSettings[prefix + "issue-review:ReceiverSubject"] = "purchasing";
                host.StartupSettings[prefix + "issue-reporting:Endpoint"] = receiver.BaseAddress + "/notify";
            }

            return host;
        }

        Guid workspace, document, checkId;
        string path, attemptPath, checkPath;
        RecoveryWrite submit;
        RecoveryEvidence pending;
        JsonElement proposed;
        await using (var host = Host(source, false))
        {
            workspace = await Activate(host, Example("issue-tracker"), receiver);
            using var editor = host.As("lukas", "issue-editors");
            document = await CreateIssue(editor, workspace, "Awaiting approval");
            path = DocumentUrl(workspace, document);
            await Transition(editor, path, "start", 1);
            if (cluster is PostgreSqlFailoverCluster live) await live.EnableSynchronousStandbyAsync(ct);
            else await cluster.CreateBaseBackupAsync(ct);

            submit = new RecoveryWrite(HttpMethod.Post, path + "/transitions/close",
                new { expectedRevision = 2, fields = new { resolution = "Repaired" } }, HttpStatusCode.Accepted);
            var receipt = await submit.ExecuteAsync(editor);
            var attemptId = receipt.GetProperty("attemptId").GetGuid();
            Assert.Equal(2, Revision(receipt));
            attemptPath = path + "/attempts/" + attemptId;
            pending = await RecoveryEvidence.CaptureAsync(source, workspace, ct);
            Assert.Equal(2, Revision(Assert.Single(pending.Documents)));
            Assert.Equal(new long[] { 1, 2 }, pending.DocumentHistory.Select(Revision));
            Assert.Empty(pending.Notifications);
            var storedReceipt = Assert.Single(pending.Receipts);
            Assert.Equal(submit.Key, storedReceipt.GetProperty("request_id").GetGuid());
            Assert.Equal(attemptId, storedReceipt.GetProperty("attempt_id").GetGuid());
            var attempt = Assert.Single(pending.Attempts);
            Assert.Equal(attemptId, attempt.GetProperty("id").GetGuid());
            Assert.Equal("pending", String(attempt, "status"));
            var check = Assert.Single(pending.Checks);
            Assert.Equal(attemptId, check.GetProperty("attempt_id").GetGuid());
            Assert.False(check.GetProperty("accepted").GetBoolean());
            checkId = check.GetProperty("id").GetGuid();
            checkPath = $"/api/workspaces/{workspace}/checks/{checkId}";
            using var service = host.As("purchasing", "issue-services");
            proposed = await service.GetFromJsonAsync<JsonElement>(checkPath, ct);
            Assert.Equal(document, proposed.GetProperty("documentId").GetGuid());
            Assert.Equal("Repaired", String(proposed.GetProperty("fields"), "resolution"));
            if (cluster is PostgreSqlPointInTimeCluster archive)
            {
                await archive.MarkRecoveryPointAsync(ct);
                var cancelled = await Write(editor, HttpMethod.Post, attemptPath + "/cancel", new { },
                    HttpStatusCode.OK);
                Assert.Equal("cancelled", String(cancelled, "status"));
            }
        }

        string restored;
        if (cluster is PostgreSqlFailoverCluster standby)
        {
            await standby.CrashPrimaryAsync(ct);
            restored = await standby.PromoteAsync(ct);
        }
        else
        {
            restored = await ((PostgreSqlPointInTimeCluster)cluster).RecoverAsync(ct);
        }

        pending.AssertSame(await RecoveryEvidence.CaptureAsync(restored, workspace, ct));
        await using var resumed = Host(restored, true, workspace);
        // Only the checker signs in before approval; the kernel must recover the original submitter's authority.
        using var checker = resumed.As("purchasing", "issue-services", "issue-delivery-readers");
        var delivered = await receiver.NextCheck();
        Assert.Equal(checkId, delivered.Id);
        Assert.True(JsonElement.DeepEquals(proposed, await checker.GetFromJsonAsync<JsonElement>(checkPath, ct)));
        var unchanged = await checker.GetFromJsonAsync<JsonElement>(path, ct);
        Assert.Equal("inProgress", String(unchanged, "state"));
        Assert.Equal(2, Revision(unchanged));
        Assert.False(unchanged.GetProperty("fields").TryGetProperty("resolution", out _));
        delivered.Response.SetResult(new WorkflowReceiver.Reply(200, true));

        var notice = await receiver.NextNotification();
        Assert.Equal(document, notice.GetProperty("documentId").GetGuid());
        Assert.Equal(3, Revision(notice));
        await WaitForAcknowledgments(checker, workspace, 1);
        using var author = resumed.As("lukas", "issue-editors");
        Assert.Equal("accepted", String(await author.GetFromJsonAsync<JsonElement>(attemptPath, ct), "status"));
        var history = await author.GetFromJsonAsync<JsonElement>(path + "/history", ct);
        Assert.Equal(new long[] { 1, 2, 3 }, history.EnumerateArray().Select(Revision));
        var decision = history[2];
        Assert.Equal("lukas", String(decision, "actorSubject"));
        Assert.Equal("close", String(decision, "transactionId"));
        Assert.Equal("done", String(decision, "toState"));
        Assert.Equal("Repaired", String(decision.GetProperty("changes").GetProperty("resolution"), "newValue"));
        var finished = await RecoveryEvidence.CaptureAsync(restored, workspace, ct);
        Assert.Single(finished.Notifications);
        Assert.True(Assert.Single(finished.Checks).GetProperty("accepted").GetBoolean());
        await submit.ReplayAsync(author);
        finished.AssertSame(await RecoveryEvidence.CaptureAsync(restored, workspace, ct));
    }
}