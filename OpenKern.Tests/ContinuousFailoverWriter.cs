using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    // Keep the client request and key until the same write has an actual success receipt.
    private static async Task<JsonElement> SendRecoveryWriteAsync(HttpClient client, RecoveryWrite command,
        Func<bool> mayDisconnect, CancellationToken ct, Action? sent = null, Action? interrupted = null)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var request = new HttpRequestMessage(command.Method, command.Path);
                request.Content = JsonContent.Create(command.Body);
                request.Headers.Add("Idempotency-Key", command.Key.ToString());
                var send = client.SendAsync(request, ct);
                sent?.Invoke();
                using var response = await send;
                if (response.StatusCode == command.Status)
                {
                    var receipt = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
                    command.RecordSuccess(receipt);
                    return receipt;
                }

                var body = await response.Content.ReadAsStringAsync(ct);
                // Under concurrent number allocation, the kernel can exhaust its internal serialization retries.
                if (!(response.StatusCode == HttpStatusCode.ServiceUnavailable &&
                      body.Contains("serialization_failure", StringComparison.Ordinal)))
                {
                    Assert.True(
                        mayDisconnect() && response.StatusCode is HttpStatusCode.ServiceUnavailable
                            or HttpStatusCode.InternalServerError,
                        $"{command.Method} {command.Path}: {(int)response.StatusCode} {body}");
                    interrupted?.Invoke();
                }
            }
            catch (Exception ex) when (mayDisconnect() && !ct.IsCancellationRequested &&
                                       IsInterruptedDatabaseRequest(ex))
            {
                interrupted?.Invoke();
            }

            await Task.Delay(100, ct);
        }
    }

    // A separate workspace lets these real edits continue committing while the sentinel writers wait for locks.
    private sealed class ContinuousFailoverWriter(
        Guid workspace,
        Guid document,
        HttpClient client,
        RecoveryWrite create,
        CancellationTokenSource lifetime) : IAsyncDisposable
    {
        private const string Subject = "continuous-editor";

        private readonly TaskCompletionSource<RecoveryWrite> disconnected =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly List<RecoveryWrite> journal = [create];
        private readonly TaskCompletionSource racing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int acknowledged = 1;
        private int finishAfter = int.MaxValue;
        private int signalAfter = int.MaxValue;
        private RecoveryEvidence? standby;
        private Task worker = Task.CompletedTask;

        public async ValueTask DisposeAsync()
        {
            await lifetime.CancelAsync();
            try
            {
                await worker;
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
            {
            }
            finally
            {
                client.Dispose();
                lifetime.Dispose();
            }
        }

        public static async Task<ContinuousFailoverWriter> StartAsync(WorkspaceApiHost host, CancellationToken ct)
        {
            var workspace = await Activate(host, Example("issue-tracker"));
            var client = host.As(Subject, "issue-editors");
            try
            {
                var create = new RecoveryWrite(HttpMethod.Post, DocumentsUrl(workspace),
                    new { typeId = "issue", fields = new { title = "Continuous edit 1" } }, HttpStatusCode.Created);
                var document = (await create.ExecuteAsync(client)).GetProperty("documentId").GetGuid();
                var writer = new ContinuousFailoverWriter(workspace, document, client, create,
                    CancellationTokenSource.CreateLinkedTokenSource(ct));
                writer.worker = writer.WriteUntilFinished();
                return writer;
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        private async Task WriteUntilFinished()
        {
            var ct = lifetime.Token;
            while (acknowledged < Volatile.Read(ref finishAfter))
            {
                var write = new RecoveryWrite(HttpMethod.Patch, DocumentUrl(workspace, document),
                    new
                    {
                        expectedRevision = acknowledged, fields = new { title = $"Continuous edit {acknowledged + 1}" }
                    }, HttpStatusCode.OK);
                await SendRecoveryWriteAsync(client, write, () => racing.Task.IsCompletedSuccessfully, ct,
                    () =>
                    {
                        if (acknowledged >= Volatile.Read(ref signalAfter)) racing.TrySetResult();
                    },
                    () => disconnected.TrySetResult(write));
                journal.Add(write);
                Interlocked.Increment(ref acknowledged);
                if (Volatile.Read(ref signalAfter) == int.MaxValue) await Task.Delay(25, ct);
            }
        }

        public async Task WaitForNextCommitAsync(CancellationToken ct)
        {
            // Wait for three more successful commits and submission of the next unlocked PATCH.
            Volatile.Write(ref signalAfter, Volatile.Read(ref acknowledged) + 3);
            await Task.WhenAny(racing.Task, worker).WaitAsync(ct);
            if (worker.IsCompleted) await worker;
            await racing.Task.WaitAsync(ct);
        }

        public async Task AssertStandbyAsync(string connectionString, CancellationToken ct)
        {
            await Task.WhenAny(disconnected.Task, worker).WaitAsync(ct);
            if (worker.IsCompleted) await worker;
            var uncertain = await disconnected.Task.WaitAsync(ct);
            // The old primary is already fenced and the standby is read-only. No further ACK can arrive here.
            standby = await RecoveryEvidence.CaptureAsync(connectionString, workspace, ct);
            var persisted = standby.Receipts.ToDictionary(row => row.GetProperty("request_id").GetGuid());
            // A commit racing primary loss may have reached the standby without returning a reply.
            RecoveryWrite[] expected = persisted.ContainsKey(uncertain.Key) ? [.. journal, uncertain] : [.. journal];
            Assert.Equal(expected.Length, persisted.Count);
            Assert.Equal(expected.Length, standby.DocumentHistory.Length);
            for (var i = 0; i < expected.Length; i++)
            {
                var row = persisted[expected[i].Key];
                Assert.Equal(i + 1L, Revision(row));
                Assert.Equal(Subject, String(row, "subject"));
                Assert.Equal(document, row.GetProperty("document_id").GetGuid());
                Assert.True(JsonElement.DeepEquals(expected[i].Body.GetProperty("fields"),
                    standby.DocumentHistory[i].GetProperty("fields")));
            }

            var current = Assert.Single(standby.Documents);
            Assert.Equal(expected.LongLength, Revision(current));
            Assert.True(JsonElement.DeepEquals(expected[^1].Body.GetProperty("fields"), current.GetProperty("fields")));
        }

        public async Task ResumeAndVerifyAsync(WorkspaceApiHost host, string connectionString, CancellationToken ct)
        {
            Volatile.Write(ref finishAfter, Volatile.Read(ref acknowledged) + 3);
            await worker.WaitAsync(ct);
            var final = await RecoveryEvidence.CaptureAsync(connectionString, workspace, ct);
            Assert.NotNull(standby);
            standby.AssertRetainedAfterWrites(final);
            final.AssertIssueWrites(journal.Select(write => (Subject, write)));
            using var observer = host.As("continuous-observer", "issue-editors");
            var path = DocumentUrl(workspace, document);
            var current = await observer.GetFromJsonAsync<JsonElement>(path, ct);
            Assert.Equal(journal.Count, Revision(current));
            Assert.True(JsonElement.DeepEquals(journal[^1].Body.GetProperty("fields"), current.GetProperty("fields")));
            var history = await observer.GetFromJsonAsync<JsonElement>(path + "/history", ct);
            Assert.Equal(Enumerable.Range(1, journal.Count).Select(i => (long)i),
                history.EnumerateArray().Select(Revision));
            foreach (var write in journal) await write.ReplayAsync(client);
            final.AssertSame(await RecoveryEvidence.CaptureAsync(connectionString, workspace, ct));
        }
    }
}
