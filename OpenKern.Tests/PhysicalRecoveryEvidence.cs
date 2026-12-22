using System.Data;
using System.Net;
using System.Text.Json;
using Npgsql;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    // The caller keeps this journal outside PostgreSQL, including the key and payload of an interrupted request.
    private sealed class RecoveryWrite(HttpMethod method, string path, object body, HttpStatusCode status)
    {
        public Guid Key { get; } = Guid.NewGuid();
        public HttpMethod Method { get; } = method;
        public string Path { get; } = path;
        public HttpStatusCode Status { get; } = status;
        public JsonElement Body { get; } = JsonSerializer.SerializeToElement(body);
        public JsonElement Receipt { get; private set; }

        public async Task<JsonElement> ExecuteAsync(HttpClient client)
        {
            var receipt = await Write(client, Method, Path, Body, Status, Key);
            RecordSuccess(receipt);
            return receipt;
        }

        public void RecordSuccess(JsonElement receipt)
        {
            Assert.Equal((int)Status, receipt.GetProperty("status").GetInt32());
            if (Receipt.ValueKind == JsonValueKind.Undefined) Receipt = receipt;
            else Assert.True(JsonElement.DeepEquals(Receipt, receipt), $"Changed receipt for {Key}.");
        }

        public Task<JsonElement> ReplayAsync(HttpClient client)
        {
            Assert.NotEqual(JsonValueKind.Undefined, Receipt.ValueKind);
            return ExecuteAsync(client);
        }
    }

    private sealed record RecoveryEvidence(
        JsonElement[] Documents,
        JsonElement[] DocumentHistory,
        JsonElement[] WorkspaceHistory,
        JsonElement[] Receipts,
        JsonElement[] Notifications,
        JsonElement[] Numbers,
        JsonElement[] Attempts,
        JsonElement[] Checks)
    {
        public static async Task<RecoveryEvidence> CaptureAsync(string connectionString, Guid workspace,
            CancellationToken ct = default)
        {
            await using var db = new NpgsqlConnection(connectionString);
            await db.OpenAsync(ct);
            await using var transaction = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);

            // Only constant SQL fragments below are interpolated. Keep every column,
            // including the receipt digest and all lease / audit metadata, in one consistent snapshot.
            async Task<JsonElement[]> Read(NpgsqlTransaction snapshot, string table, string order,
                string filter = "workspace_id = $1")
            {
                await using var command = new NpgsqlCommand(
                    $"SELECT to_jsonb(t)::text FROM {table} t WHERE {filter} ORDER BY {order}", snapshot.Connection, snapshot);
                command.Parameters.AddWithValue(workspace);
                await using var reader = await command.ExecuteReaderAsync(ct);
                var rows = new List<JsonElement>();
                while (await reader.ReadAsync(ct))
                    rows.Add(JsonSerializer.Deserialize<JsonElement>(reader.GetString(0)));
                return rows.ToArray();
            }

            var result = new RecoveryEvidence(await Read(transaction, "documents", "document_id"),
                await Read(transaction, "document_history", "document_id, revision"), await Read(transaction, "workspace_history", "id"),
                await Read(transaction, "document_receipts", "issuer, subject, request_id"),
                await Read(transaction, "revision_notifications", "id"),
                await Read(transaction, "document_numbers", "number"), await Read(transaction, "transition_attempts", "id"),
                await Read(transaction, "transition_checks", "id",
                    "attempt_id IN (SELECT id FROM transition_attempts WHERE workspace_id = $1)"));
            await transaction.CommitAsync(ct);
            return result;
        }

        public void AssertSame(RecoveryEvidence actual)
        {
            AssertBusinessRows(actual);
            SameRows("revision_notifications", Notifications, actual.Notifications);
        }

        private void AssertBusinessRows(RecoveryEvidence actual)
        {
            SameRows("documents", Documents, actual.Documents);
            SameRows("document_history", DocumentHistory, actual.DocumentHistory);
            SameRows("workspace_history", WorkspaceHistory, actual.WorkspaceHistory);
            SameRows("document_receipts", Receipts, actual.Receipts);
            SameRows("document_numbers", Numbers, actual.Numbers);
            SameRows("transition_attempts", Attempts, actual.Attempts);
            SameRows("transition_checks", Checks, actual.Checks);
        }

        private static void SameRows(string table, JsonElement[] expected, JsonElement[] actual)
        {
            Assert.True(expected.Length == actual.Length,
                $"{table}: expected {expected.Length} rows, found {actual.Length}.");
            for (var i = 0; i < expected.Length; i++)
                Assert.True(JsonElement.DeepEquals(expected[i], actual[i]), $"{table}: row {i} changed.");
        }

        // The source can accept more writes between capture and loss of the primary.
        public void AssertRetainedAfterWrites(RecoveryEvidence actual)
        {
            foreach (var (before, after) in new[]
                     {
                         (DocumentHistory, actual.DocumentHistory), (Receipts, actual.Receipts),
                         (Numbers, actual.Numbers), (Notifications, actual.Notifications)
                     })
            foreach (var row in before)
                Assert.Contains(after, other => JsonElement.DeepEquals(row, other));
            SameRows("workspace_history", WorkspaceHistory, actual.WorkspaceHistory);
            foreach (var before in Documents)
            {
                var after = actual.Documents.Single(doc => DocumentId(doc) == DocumentId(before));
                Assert.True(Revision(after) >= Revision(before));
                Assert.Equal(String(before, "number"), String(after, "number"));
                if (Revision(after) == Revision(before)) Assert.True(JsonElement.DeepEquals(before, after));
            }
        }

        // The sustained-write test creates and edits numbered issues; every write has a receipt and an audit revision.
        public void AssertIssueWrites(IEnumerable<(string Subject, RecoveryWrite Write)> writes)
        {
            var ledger = writes.ToArray();
            Assert.NotEmpty(ledger);
            Assert.Equal(ledger.Length, Receipts.Length);
            Assert.Equal(ledger.Length, DocumentHistory.Length);
            Assert.Equal(ledger.Length, ledger.Select(entry => entry.Write.Key).Distinct().Count());
            var persisted = Receipts.ToDictionary(row => row.GetProperty("request_id").GetGuid());
            var documents = ledger.GroupBy(entry => entry.Write.Receipt.GetProperty("documentId").GetGuid()).ToArray();
            Assert.Equal(documents.Length, Documents.Length);
            Assert.Equal(Documents.Select(d => String(d, "number")).Order(),
                Numbers.Select(n => String(n, "number")).Order());
            foreach (var group in documents)
            {
                var document = Documents.Single(row => DocumentId(row) == group.Key);
                var history = DocumentHistory.Where(row => DocumentId(row) == group.Key).ToArray();
                var ordered = group.OrderBy(entry => Revision(entry.Write.Receipt)).ToArray();
                Assert.Equal(ordered.Length, history.Length);
                for (var i = 0; i < ordered.Length; i++)
                {
                    var (subject, write) = ordered[i];
                    var row = persisted[write.Key];
                    Assert.Equal(WorkspaceApiHost.Issuer, String(row, "issuer"));
                    Assert.Equal(subject, String(row, "subject"));
                    Assert.Equal(group.Key, DocumentId(row));
                    Assert.Equal(i + 1L, Revision(row));
                    Assert.Equal(i + 1L, Revision(write.Receipt));
                    Assert.Equal(write.Receipt.GetProperty("status").GetInt32(), row.GetProperty("status").GetInt32());
                    Assert.Equal(i + 1L, Revision(history[i]));
                    Assert.Equal(subject, String(history[i], "actor_subject"));
                    Assert.Equal(WorkspaceApiHost.Issuer, String(history[i], "actor_issuer"));
                    Assert.Equal(i == 0 ? "create" : "edit", String(history[i], "action"));
                    Assert.Equal(i == 0 ? null : "todo", String(history[i], "from_state"));
                    Assert.Equal("todo", String(history[i], "to_state"));
                    // Each write in these lanes supplies a new title, the only field on these issues.
                    var expectedFields = write.Body.GetProperty("fields");
                    Assert.True(JsonElement.DeepEquals(expectedFields, history[i].GetProperty("fields")));
                    var oldTitle = i == 0 ? null : String(ordered[i - 1].Write.Body.GetProperty("fields"), "title");
                    var changes = JsonSerializer.SerializeToElement(new
                    {
                        title = new { oldValue = oldTitle, newValue = String(expectedFields, "title") }
                    });
                    Assert.True(JsonElement.DeepEquals(changes, history[i].GetProperty("changes")));
                }

                Assert.Equal(history.LongLength, Revision(document));
                Assert.Equal(String(history[^1], "to_state"), String(document, "state"));
                Assert.True(JsonElement.DeepEquals(history[^1].GetProperty("fields"), document.GetProperty("fields")));
            }
        }

        public void AssertDelivered(RecoveryEvidence actual)
        {
            AssertBusinessRows(actual);
            Assert.Equal(Notifications.Length, actual.Notifications.Length);
            Assert.Contains(Notifications, row => row.GetProperty("acknowledged_at").ValueKind == JsonValueKind.Null);
            for (var i = 0; i < Notifications.Length; i++)
            {
                var before = Notifications[i];
                var after = actual.Notifications[i];
                if (before.GetProperty("acknowledged_at").ValueKind != JsonValueKind.Null)
                {
                    Assert.True(JsonElement.DeepEquals(before, after), "Existing acknowledgment changed.");
                    continue;
                }

                Assert.Equal(JsonValueKind.Null, before.GetProperty("skipped_at").ValueKind);
                Assert.Equal(JsonValueKind.Null, after.GetProperty("lease_id").ValueKind);
                Assert.True(after.GetProperty("acknowledged_at").GetDateTimeOffset() > DateTimeOffset.UnixEpoch);
                foreach (var property in before.EnumerateObject())
                    if (property.Name is not ("available_at" or "lease_id" or "acknowledged_at"))
                        Assert.True(JsonElement.DeepEquals(property.Value, after.GetProperty(property.Name)),
                            property.Name);
            }
        }

        private static Guid DocumentId(JsonElement row)
        {
            return row.GetProperty("document_id").GetGuid();
        }
    }
}