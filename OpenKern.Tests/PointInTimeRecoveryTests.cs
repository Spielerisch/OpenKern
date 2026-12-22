using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using OpenKern.CrossCutting.Persistence;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task PhysicalPointInTimeRecoveryRestoresTheNamedCutAndRedeliversTheSamePendingEvent()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var token = deadline.Token;
        await using var cluster = await PostgreSqlPointInTimeCluster.StartAsync(token);
        var source = cluster.SourceConnectionString;
        var options = new DbContextOptionsBuilder<OpenKernDbContext>().UseNpgsql(source).Options;
        await using (var db = new OpenKernDbContext(options))
        {
            await db.Database.MigrateAsync(token);
        }

        using var rsa = RSA.Create(2048);
        var signingKey = new RsaSecurityKey(rsa) { KeyId = "pitr-issuer" };
        var receiptKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        await using var receiver = await WorkflowReceiver.Start(true);
        var effects = new HashSet<(Guid Document, long Revision)>();

        WorkspaceApiHost OpenHost(string connectionString, bool deliver, Guid? workspaceId = null)
        {
            var host = new WorkspaceApiHost(connectionString, signingKey, deliver);
            host.StartupSettings["DocumentWrites:ReceiptKey"] = receiptKey;
            if (workspaceId.HasValue)
                host.StartupSettings[$"Destinations:{workspaceId}:issue-reporting:Endpoint"] =
                    receiver.BaseAddress + "/notify";
            return host;
        }

        static HttpClient Author(WorkspaceApiHost host)
        {
            return host.As("lukas", "issue-editors", "issue-admins", "issue-audit-readers", "issue-delivery-readers");
        }

        // This receiver serves one destination in one workspace. Its effects survive both database timelines.
        async Task Accept(WorkflowReceiver destination, Guid documentId, long revision, bool newEffect)
        {
            var notification = await destination.NextNotificationRequest();
            var key = (notification.Envelope.GetProperty("documentId").GetGuid(), Revision(notification.Envelope));
            Assert.Equal((documentId, revision), key);
            Assert.Equal(newEffect, effects.Add(key));
            notification.Response.SetResult(204);
        }

        var definition = Example("issue-tracker");
        foreach (var transition in new[] { "start", "review", "resume" })
            definition["documentTypes"]!["issue"]!["workflow"]!["transitions"]![transition]!["notifications"] =
                new JsonArray("issue-reporting");
        Guid workspace;
        Guid document;
        RecoveryWrite create;
        RecoveryWrite start;
        await using (var host = OpenHost(source, true))
        {
            workspace = await Activate(host, definition, receiver);
            using var author = Author(host);
            create = new RecoveryWrite(HttpMethod.Post, DocumentsUrl(workspace),
                new { typeId = "issue", fields = new { title = "Original report" } }, HttpStatusCode.Created);
            document = (await create.ExecuteAsync(author)).GetProperty("documentId").GetGuid();
            start = new RecoveryWrite(HttpMethod.Post, DocumentUrl(workspace, document) + "/transitions/start",
                new { expectedRevision = 1 }, HttpStatusCode.OK);
            Assert.Equal(2, Revision(await start.ExecuteAsync(author)));
            await Accept(receiver, document, 2, true);
            await WaitForAcknowledgments(author, workspace, 1);
        }

        // The base only has revisions 1–2. The review, receipt, pending notification and grant require WAL.
        await cluster.CreateBaseBackupAsync(token);
        var path = DocumentUrl(workspace, document);
        var assignments = $"/api/workspaces/{workspace}/role-assignments";
        var workspaceHistory = $"/api/workspaces/{workspace}/history";
        var deliveries = $"/api/workspaces/{workspace}/deliveries";
        var review = new RecoveryWrite(HttpMethod.Post, path + "/transitions/review",
            new { expectedRevision = 2 }, HttpStatusCode.OK);
        RecoveryEvidence cut;
        var apiCut = new Dictionary<string, JsonElement>();
        await using (var paused = OpenHost(source, false))
        {
            using var author = Author(paused);
            Assert.Equal(3, Revision(await review.ExecuteAsync(author)));
            await GrantRole(author, assignments, Binding("pre-target-reader", "receiver"));
            foreach (var endpoint in new[]
                     {
                         path, path + "/history", workspaceHistory, deliveries, assignments, DefinitionUrl(workspace)
                     })
                apiCut[endpoint] = await author.GetFromJsonAsync<JsonElement>(endpoint, token);
            var ordered = apiCut[deliveries].EnumerateArray().OrderBy(Revision).ToArray();
            Assert.Equal(new long[] { 2, 3 }, ordered.Select(Revision));
            Assert.Equal(new[] { "acknowledged", "pending" }, ordered.Select(row => String(row, "status")));
            Assert.Equal(new long[] { 1, 2, 3 }, apiCut[path + "/history"].EnumerateArray().Select(Revision));
            var grant = Assert.Single(apiCut[workspaceHistory].EnumerateArray(),
                e => String(e, "action") == "role_assigned");
            Assert.Equal("pre-target-reader", String(grant, "targetSubject"));
            Assert.Equal("lukas", String(grant, "actorSubject"));
            cut = await RecoveryEvidence.CaptureAsync(source, workspace, token);
            Assert.Equal(3, cut.Receipts.Length);
            await cluster.MarkRecoveryPointAsync(token);
        }

        var resume = new RecoveryWrite(HttpMethod.Post, path + "/transitions/resume",
            new { expectedRevision = 3, fields = new { title = "After target" } }, HttpStatusCode.OK);
        var extra = new RecoveryWrite(HttpMethod.Post, DocumentsUrl(workspace),
            new { typeId = "issue", fields = new { title = "Exists only on the old timeline" } },
            HttpStatusCode.Created);
        Guid excludedDocument;
        await using (var later = OpenHost(source, true, workspace))
        {
            using var author = Author(later);
            Assert.Equal(4, Revision(await resume.ExecuteAsync(author)));
            excludedDocument = (await extra.ExecuteAsync(author)).GetProperty("documentId").GetGuid();
            await GrantRole(author, assignments, Binding("post-target-reader", "receiver"));
            await Accept(receiver, document, 3, true);
            await Accept(receiver, document, 4, true);
            await WaitForAcknowledgments(author, workspace, 3);
            using var granted = later.As("post-target-reader");
            Assert.Equal("After target",
                String((await granted.GetFromJsonAsync<JsonElement>(path, token)).GetProperty("fields"), "title"));
            var oldRevision = await granted.GetFromJsonAsync<JsonElement>(path + "/revisions/4", token);
            Assert.Equal("resume", String(oldRevision, "transactionId"));
            Assert.Equal("After target", String(oldRevision.GetProperty("changes").GetProperty("title"), "newValue"));
            var laterRows = await RecoveryEvidence.CaptureAsync(source, workspace, token);
            Assert.Equal(2, laterRows.Documents.Length);
            Assert.Equal(5, laterRows.Receipts.Length);
            Assert.Contains(laterRows.Receipts, r => r.GetProperty("request_id").GetGuid() == resume.Key);
            Assert.Contains(laterRows.Receipts, r => r.GetProperty("request_id").GetGuid() == extra.Key);
        }

        var restored = await cluster.RecoverAsync(token);
        await using (var inspected = OpenHost(restored, false))
        {
            using var author = Author(inspected);
            cut.AssertSame(await RecoveryEvidence.CaptureAsync(restored, workspace, token));
            foreach (var (endpoint, snapshot) in apiCut)
                Assert.True(
                    JsonElement.DeepEquals(snapshot, await author.GetFromJsonAsync<JsonElement>(endpoint, token)),
                    endpoint);
            using var stillGranted = inspected.As("pre-target-reader");
            Assert.Equal(3, Revision(await stillGranted.GetFromJsonAsync<JsonElement>(path, token)));
            using var excluded = inspected.As("post-target-reader");
            await Error(await excluded.GetAsync(path, token), HttpStatusCode.Forbidden);
            await Error(await author.GetAsync(DocumentUrl(workspace, excludedDocument), token),
                HttpStatusCode.NotFound);
            foreach (var write in new[] { create, start, review }) await write.ReplayAsync(author);
            cut.AssertSame(await RecoveryEvidence.CaptureAsync(restored, workspace, token));
        }

        await using var resumed = OpenHost(restored, true, workspace);
        using var editor = Author(resumed);
        await Accept(receiver, document, 3, false);
        await WaitForAcknowledgments(editor, workspace, 2);
        cut.AssertDelivered(await RecoveryEvidence.CaptureAsync(restored, workspace, token));
        Assert.Equal(3, effects.Count);
        var fresh = new RecoveryWrite(HttpMethod.Patch, path,
            new { expectedRevision = 3, fields = new { title = "Committed after recovery" } }, HttpStatusCode.OK);
        Assert.Equal(4, Revision(await fresh.ExecuteAsync(editor)));
        await fresh.ReplayAsync(editor);
        var newRevision = await editor.GetFromJsonAsync<JsonElement>(path + "/revisions/4", token);
        Assert.Equal("edit", String(newRevision, "action"));
        Assert.Equal("Committed after recovery",
            String(newRevision.GetProperty("changes").GetProperty("title"), "newValue"));
        Assert.Equal(new long[] { 1, 2, 3, 4 },
            (await editor.GetFromJsonAsync<JsonElement>(path + "/history", token)).EnumerateArray().Select(Revision));
    }
}