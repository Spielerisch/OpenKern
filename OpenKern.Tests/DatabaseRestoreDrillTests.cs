using System.Data;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using OpenKern.CrossCutting.Persistence;
using Testcontainers.PostgreSql;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task LogicalBackupRestoresCommittedReceiptsHistoryAndPendingDeliveryToAFreshServer()
    {
        const string database = "restore_drill";
        const string archive = "/tmp/openkern-recovery.dump";
        await using var source = new PostgreSqlBuilder("postgres:18.6").WithDatabase(database).Build();
        await using var target = new PostgreSqlBuilder("postgres:18.6").WithDatabase(database).Build();
        await Task.WhenAll(source.StartAsync(), target.StartAsync());
        using var rsa = RSA.Create(2048);
        var issuerKey = new RsaSecurityKey(rsa) { KeyId = "recovery-issuer" };
        var restoredSecret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        WorkspaceApiHost OpenHost(PostgreSqlContainer server, bool deliver)
        {
            var host = new WorkspaceApiHost(server.GetConnectionString(), issuerKey, deliver);
            host.StartupSettings["DocumentWrites:ReceiptKey"] = restoredSecret;
            return host;
        }

        await using var receiver = await WorkflowReceiver.Start();

        var options = new DbContextOptionsBuilder<OpenKernDbContext>().UseNpgsql(source.GetConnectionString()).Options;
        await using (var db = new OpenKernDbContext(options))
        {
            await db.Database.MigrateAsync();
        }

        var definition = Example("issue-tracker");
        foreach (var action in new[] { "start", "review" })
            definition["documentTypes"]!["issue"]!["workflow"]!["transitions"]![action]!["notifications"] =
                new JsonArray("issue-reporting");
        Guid workspace;
        Guid document;
        await using (var running = OpenHost(source, true))
        {
            workspace = await Activate(running, definition, receiver);
            using var author = running.As("lukas", "issue-editors", "issue-delivery-readers");
            document = await CreateIssue(author, workspace, "Restorable issue");
            await Transition(author, DocumentUrl(workspace, document), "start", 1);
            var sent = await receiver.NextNotification();
            Assert.Equal(document, sent.GetProperty("documentId").GetGuid());
            Assert.Equal(2, Revision(sent));
            await WaitForAcknowledgments(author, workspace, 1);
        }

        var path = DocumentUrl(workspace, document);
        var review = new { expectedRevision = 2 };
        var requestKey = Guid.NewGuid();
        JsonElement receipt;
        var workspaceHistory = $"/api/workspaces/{workspace}/history";
        var deliveriesPath = $"/api/workspaces/{workspace}/deliveries";
        string[] paths = [path, path + "/history", DefinitionUrl(workspace), workspaceHistory, deliveriesPath];
        var expected = new Dictionary<string, JsonElement>();
        byte[] backup;
        // Keep the second notification pending until the recovered database is inspected.
        await using (var paused = OpenHost(source, false))
        {
            using var author = paused.As("lukas", "issue-editors", "issue-admins", "issue-audit-readers",
                "issue-delivery-readers");
            receipt = await Write(author, HttpMethod.Post, path + "/transitions/review", review, HttpStatusCode.OK,
                requestKey);
            Assert.Equal(3, Revision(receipt));
            foreach (var endpoint in paths) expected[endpoint] = await author.GetFromJsonAsync<JsonElement>(endpoint);
            var deliveries = expected[deliveriesPath].EnumerateArray().OrderBy(Revision).ToArray();
            Assert.Equal(new[] { "acknowledged", "pending" }, deliveries.Select(d => String(d, "status")));
            Assert.Equal(new long[] { 2, 3 }, deliveries.Select(Revision));
            Assert.Equal(new long[] { 1, 2, 3 }, expected[path + "/history"].EnumerateArray().Select(Revision));
            Assert.NotEmpty(expected[workspaceHistory].EnumerateArray());

            await using var connection = new NpgsqlConnection(source.GetConnectionString());
            await connection.OpenAsync();
            await using var snapshot = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead);
            await using var export = new NpgsqlCommand("SELECT pg_export_snapshot()", connection, snapshot);
            var snapshotId = (string)(await export.ExecuteScalarAsync())!;
            var dump = source.ExecAsync([
                "pg_dump", "-U", "postgres", "-d", database, "--snapshot", snapshotId,
                "--format=custom", "--file", archive
            ]);
            for (var i = 0; i < 16; i++)
                await Write(author, HttpMethod.Patch, path,
                    new { expectedRevision = 3 + i, fields = new { title = $"After backup {i}" } }, HttpStatusCode.OK);
            var completed = await dump;
            Assert.True(completed.ExitCode == 0, completed.Stderr);
            await snapshot.CommitAsync();
            Assert.Equal(19, Revision(await author.GetFromJsonAsync<JsonElement>(path)));
            backup = await source.ReadFileAsync(archive);
        }

        await source.StopAsync();

        await target.CopyAsync(backup, archive);
        var restore = await target.ExecAsync([
            "pg_restore", "-U", "postgres", "-d", database, "--exit-on-error",
            "--single-transaction", "--no-owner", "--no-privileges", archive
        ]);
        Assert.True(restore.ExitCode == 0, restore.Stderr);
        await using (var recovered = OpenHost(target, false))
        {
            using var author = recovered.As("lukas", "issue-editors", "issue-admins", "issue-audit-readers",
                "issue-delivery-readers");
            var replay = await Write(author, HttpMethod.Post, path + "/transitions/review", review, HttpStatusCode.OK,
                requestKey);
            Assert.True(JsonElement.DeepEquals(receipt, replay));
            foreach (var (endpoint, before) in expected)
                Assert.True(JsonElement.DeepEquals(before, await author.GetFromJsonAsync<JsonElement>(endpoint)),
                    endpoint);
        }

        await using var resumed = OpenHost(target, true);
        resumed.StartupSettings[$"Destinations:{workspace}:issue-reporting:Endpoint"] =
            receiver.BaseAddress + "/notify";
        using var reader = resumed.As("reporting", "issue-delivery-readers", "issue-services");
        var pending = await receiver.NextNotification();
        Assert.Equal(document, pending.GetProperty("documentId").GetGuid());
        Assert.Equal(3, Revision(pending));
        var statuses = await WaitForAcknowledgments(reader, workspace, 2);
        var previousAcknowledgment = expected[deliveriesPath].EnumerateArray().Single(d => Revision(d) == 2);
        Assert.True(JsonElement.DeepEquals(previousAcknowledgment,
            statuses.EnumerateArray().Single(d => Revision(d) == 2)));
        Assert.Equal("review",
            String(await reader.GetFromJsonAsync<JsonElement>(path + "/revisions/3"), "transactionId"));
    }

    private static async Task<JsonElement> WaitForAcknowledgments(HttpClient caller, Guid workspace, int expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (true)
        {
            var rows = await caller.GetFromJsonAsync<JsonElement>($"/api/workspaces/{workspace}/deliveries",
                timeout.Token);
            if (rows.EnumerateArray().Count(row => String(row, "status") == "acknowledged") == expected) return rows;
            await Task.Delay(50, timeout.Token);
        }
    }
}