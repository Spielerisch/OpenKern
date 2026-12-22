using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using OpenKern.Client.Components.WorkspacesAndDefinitions.DefinitionProposals.DataAccess;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task FixedBackfillIsMaskedOnRetirementAndPurgedFromTheDocumentAndRevision()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var workspace = await Activate(host, definition);
        using var owner = host.As("steward", "issue-admins", "issue-editors", "issue-audit-readers");
        owner.BaseAddress = new Uri(owner.BaseAddress!, "api/");
        var proposals = new InitialProposalClient(owner);
        var issue = await CreateIssue(owner, workspace, "Before migration");
        var url = DocumentUrl(workspace, issue);
        var fields = definition["documentTypes"]!["issue"]!["fields"]!.AsObject();
        fields["routing"] = JsonNode.Parse("""{"type":"text","label":"Routing","required":true}""");
        var original = await StageMigration(owner, workspace, definition);
        var marker = $"synthetic-{Guid.NewGuid():N}";
        var rule = new FieldBackfill("issue", "routing", JsonSerializer.SerializeToElement(marker));
        await proposals.BackfillAsync(workspace, await proposals.PreviewAsync(workspace, original, default), rule, default);
        var preview = await proposals.PreviewAsync(workspace, original, default);
        Assert.True(preview.Ready);
        var impact = Assert.Single(preview.Diagnostics, d => d.DocumentId == issue && d.Code == "field_backfilled");
        Assert.Equal(marker, impact.ProposedValue!.Value.GetString());
        await proposals.ApplyAsync(workspace, preview, default);

        await using var db = new NpgsqlConnection(fixture.ConnectionString);
        await db.OpenAsync();
        var applied = await proposals.PreviewAsync(workspace, original, default);
        Assert.Equal(marker, Assert.Single(applied.Backfills).Value.GetString());
        var document = await owner.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal(marker, String(document.GetProperty("fields"), "routing"));
        var revision = url + "/revisions/" + Revision(document);
        await CheckStoredCopies(db, marker);

        fields.Remove("routing");
        var retirement = await StageMigration(owner, workspace, definition);
        await proposals.ApplyAsync(workspace, await proposals.PreviewAsync(workspace, retirement, default), default);
        await CheckRetiredReads(owner);
        await CheckStoredCopies(db, marker);

        using var requester = host.As("requester", "issue-purge-requesters");
        using var executor = host.As("executor", "issue-purge-executors");
        var purges = $"/api/workspaces/{workspace}/field-purges";
        var request = await Write(requester, HttpMethod.Post, purges, new { typeId = "issue", fieldId = "routing" },
            HttpStatusCode.Created);
        var purge = request.GetProperty("purgeId").GetGuid();
        await CheckRetiredReads(owner);
        await CheckStoredCopies(db, marker);

        var receipt = await Write(executor, HttpMethod.Post, $"{purges}/{purge}/execute", new { }, HttpStatusCode.OK);
        Assert.Equal("executed", String(receipt, "status"));
        await CheckStoredCopies(db, null);
        var history = await owner.GetFromJsonAsync<JsonElement>(revision);
        Assert.False(history.GetProperty("fields").TryGetProperty("routing", out _));
        Assert.False(history.GetProperty("changes").TryGetProperty("routing", out _));
        await CheckMaskedProposal(owner);
        var audit = await owner.GetFromJsonAsync<JsonElement>($"/api/workspaces/{workspace}/history");
        var entry = Assert.Single(audit.EnumerateArray(), e => String(e, "action") == "field_purged");
        Assert.Equal(purge, entry.GetProperty("purgeRequestId").GetGuid());
        Assert.Equal("routing", String(entry, "fieldId"));
        Assert.DoesNotContain(marker, await StoredPurgeAudit(db, workspace));

        async Task CheckRetiredReads(HttpClient client)
        {
            var current = await client.GetFromJsonAsync<JsonElement>(url);
            Assert.False(current.GetProperty("fields").TryGetProperty("routing", out _));
            var snapshot = await client.GetFromJsonAsync<JsonElement>(revision);
            Assert.Equal(marker, String(snapshot.GetProperty("fields"), "routing"));
            Assert.Equal(marker, String(snapshot.GetProperty("changes").GetProperty("routing"), "newValue"));
            await CheckMaskedProposal(client);
        }

        async Task CheckMaskedProposal(HttpClient client)
        {
            var response = await client.GetFromJsonAsync<JsonElement>(ProposalPath(workspace, original));
            Assert.DoesNotContain(marker, response.GetRawText());
            var saved = Assert.Single(response.GetProperty("backfills").EnumerateArray());
            Assert.Equal(JsonValueKind.Null, saved.GetProperty("value").ValueKind);
        }

        async Task CheckStoredCopies(NpgsqlConnection connection, string? expected)
        {
            await using var query = new NpgsqlCommand("""
                SELECT d.fields ->> 'routing', h.fields ->> 'routing', h.changes #>> '{routing,newValue}',
                       d.fields ? 'routing' OR h.fields ? 'routing' OR h.changes ? 'routing'
                FROM documents d JOIN document_history h USING (workspace_id, document_id)
                WHERE d.workspace_id = $1 AND d.document_id = $2 AND d.type_id = 'issue' AND h.revision = $3
                """, connection);
            query.Parameters.AddWithValue(workspace);
            query.Parameters.AddWithValue(issue);
            query.Parameters.AddWithValue(Revision(document));
            await using var row = await query.ExecuteReaderAsync();
            Assert.True(await row.ReadAsync());
            Assert.Equal(expected is not null, row.GetBoolean(3));
            for (var i = 0; i < 3; i++)
                Assert.Equal(expected, row.IsDBNull(i) ? null : row.GetString(i));
        }
    }

    [Fact]
    public async Task ResolutionPurgeErasesPersistedCopiesAndKeepsScopedAuditAfterRestart()
    {
        var definition = Example("issue-tracker");
        // The same field ID is legal on another document type.
        definition["documentTypes"]!["note"] = JsonNode.Parse("""
                                                              { "label": "Note", "fields": { "resolution": { "label": "Resolution", "type": "text" } } }
                                                              """);
        definition["roles"]!["editor"]!["documents"]!["note"] =
            JsonNode.Parse("""{ "actions": ["read","create","readHistory"] }""");
        await using var db = new NpgsqlConnection(fixture.ConnectionString);
        await db.OpenAsync();
        Guid workspace, otherWorkspace, otherIssue, note, issue, archive, purgeId;
        string pendingPath, explicitPath, originalMetadata;
        JsonElement completed;
        var scope = new { typeId = "issue", fieldId = "resolution" };
        await using (var host = fixture.OpenHost(false))
        {
            workspace = await Activate(host, definition);
            otherWorkspace = await Activate(host, Example("issue-tracker"));
            using var manager = host.As("manager", "issue-admins");
            using var editor = host.As("author", "issue-editors");
            using var requester = host.As("requester", "issue-purge-requesters");
            using var executor = host.As("executor", "issue-purge-executors");
            var purges = $"/api/workspaces/{workspace}/field-purges";
            await Error(await requester.PostAsJsonAsync(purges, scope), HttpStatusCode.Conflict, "field_not_retired");
            otherIssue = await CreateDocument(editor, otherWorkspace, "issue",
                new { title = "Separate workspace", resolution = "Keep workspace value" });
            note = await CreateDocument(editor, workspace, "note", new { resolution = "Keep note value" });
            archive = await CreateDocument(editor, workspace, "issue",
                new { title = "Archived", resolution = "erase-me archived" });
            await Write(editor, HttpMethod.Post, DocumentUrl(workspace, archive) + "/archive",
                new { expectedRevision = 1 }, HttpStatusCode.OK);
            issue = await CreateDocument(editor, workspace, "issue",
                new { title = "Initial", resolution = "erase-me old" });
            var active = DocumentUrl(workspace, issue);
            await Write(editor, HttpMethod.Patch, active, new
            {
                expectedRevision = 1, fields = new { title = "Updated", resolution = "erase-me latest" }
            }, HttpStatusCode.OK);
            await Write(editor, HttpMethod.Patch, active,
                new { expectedRevision = 2, fields = new { resolution = "erase-me field-only edit" } },
                HttpStatusCode.OK);
            // A genuine no-op remains distinguishable from an edit whose only change was erased.
            await Write(editor, HttpMethod.Patch, active,
                new { expectedRevision = 3, fields = new { title = "Updated" } }, HttpStatusCode.OK);
            await Transition(editor, active, "start", 4);
            var inherited = await Write(editor, HttpMethod.Post, active + "/transitions/close",
                new { expectedRevision = 5, fields = new { title = "In flight" } }, HttpStatusCode.Accepted);
            pendingPath = active + "/attempts/" + inherited.GetProperty("attemptId").GetGuid();
            var second = DocumentUrl(workspace, await CreateIssue(editor, workspace, "Another checked edit"));
            await Transition(editor, second, "start", 1);
            var staged = await Write(editor, HttpMethod.Post, second + "/transitions/close",
                new { expectedRevision = 2, fields = new { resolution = "erase-me staged-only" } },
                HttpStatusCode.Accepted);
            explicitPath = second + "/attempts/" + staged.GetProperty("attemptId").GetGuid();

            await RetireResolution(manager, workspace, definition);
            Assert.Equal("pending", String(await editor.GetFromJsonAsync<JsonElement>(pendingPath), "status"));
            Assert.Equal("cancelled", String(await editor.GetFromJsonAsync<JsonElement>(explicitPath), "status"));
            var before = await ResolutionCopies(db, workspace);
            Assert.All(before, count => Assert.True(count > 0));
            originalMetadata = await BusinessAuditMetadata(db, workspace);
            await Error(await executor.PostAsJsonAsync(purges, scope), HttpStatusCode.Forbidden);
            await Error(await manager.PostAsJsonAsync(purges, scope), HttpStatusCode.Forbidden);
            var pending = await Write(requester, HttpMethod.Post, purges, scope, HttpStatusCode.Created);
            purgeId = pending.GetProperty("purgeId").GetGuid();
            Assert.Equal("pending", String(pending, "status"));
            Assert.Equal("requester", String(pending.GetProperty("requestedBy"), "subject"));
            Assert.Equal(before, await ResolutionCopies(db, workspace));
            var execute = $"{purges}/{purgeId}/execute";
            await Error(await requester.PostAsync(execute, null), HttpStatusCode.Forbidden);
            await Error(await manager.PostAsync(execute, null), HttpStatusCode.Forbidden);
            var results = await Task.WhenAll(
                Write(executor, HttpMethod.Post, execute, new { }, HttpStatusCode.OK),
                Write(executor, HttpMethod.Post, execute, new { }, HttpStatusCode.OK));
            completed = results[0];
            Assert.True(JsonElement.DeepEquals(completed, results[1]));
            Assert.Equal("executed", String(completed, "status"));
            Assert.Equal("executor", String(completed.GetProperty("executedBy"), "subject"));
        }

        await using var restarted = fixture.OpenHost(false);
        using var reader = restarted.As("author", "issue-editors");
        using var custodian = restarted.As("custodian", "issue-purge-requesters", "issue-purge-executors");
        var collection = $"/api/workspaces/{workspace}/field-purges";
        Assert.True(JsonElement.DeepEquals(completed,
            await Write(custodian, HttpMethod.Post, collection, scope, HttpStatusCode.OK)));
        Assert.True(JsonElement.DeepEquals(completed,
            await Write(custodian, HttpMethod.Post, $"{collection}/{purgeId}/execute", new { }, HttpStatusCode.OK)));
        Assert.All(await ResolutionCopies(db, workspace), count => Assert.Equal(0, count));
        Assert.Equal(originalMetadata, await BusinessAuditMetadata(db, workspace));
        var cancelled = await reader.GetFromJsonAsync<JsonElement>(pendingPath);
        Assert.Equal("cancelled", String(cancelled, "status"));
        Assert.Equal("field_purged", String(cancelled, "reason"));
        Assert.Equal("cancelled", String(await reader.GetFromJsonAsync<JsonElement>(explicitPath), "status"));
        foreach (var document in new[] { issue, archive })
        {
            var path = DocumentUrl(workspace, document);
            foreach (var read in new[] { path, path + "/history", path + "/revisions/2" })
            {
                var json = await reader.GetFromJsonAsync<JsonElement>(read);
                Assert.DoesNotContain("erase-me", json.GetRawText());
                Assert.DoesNotContain("resolution", json.GetRawText(), StringComparison.OrdinalIgnoreCase);
            }
        }

        var issuePath = DocumentUrl(workspace, issue);
        var revisions = await reader.GetFromJsonAsync<JsonElement>(issuePath + "/history");
        Assert.Equal(new long[] { 1, 2, 4, 5 }, revisions.EnumerateArray().Select(Revision));
        var erasedEdit = await reader.GetFromJsonAsync<JsonElement>(issuePath + "/revisions/3");
        Assert.Equal("edit", String(erasedEdit, "action"));
        Assert.Equal("author", String(erasedEdit, "actorSubject"));
        Assert.Empty(erasedEdit.GetProperty("changes").EnumerateObject());
        Assert.DoesNotContain("resolution", erasedEdit.GetRawText(), StringComparison.OrdinalIgnoreCase);
        foreach (var (path, retained) in new[]
                 {
                     (DocumentUrl(otherWorkspace, otherIssue), "Keep workspace value"),
                     (DocumentUrl(workspace, note), "Keep note value")
                 })
        {
            Assert.Equal(retained,
                String((await reader.GetFromJsonAsync<JsonElement>(path)).GetProperty("fields"), "resolution"));
            var old = await reader.GetFromJsonAsync<JsonElement>(path + "/revisions/1");
            Assert.Equal(retained, String(old.GetProperty("changes").GetProperty("resolution"), "newValue"));
        }

        var auditPath = $"/api/workspaces/{workspace}/history";
        await Error(await reader.GetAsync(auditPath), HttpStatusCode.Forbidden);
        using var auditor = restarted.As("audit", "issue-audit-readers");
        var audit = await auditor.GetFromJsonAsync<JsonElement>(auditPath);
        Assert.DoesNotContain("erase-me", audit.GetRawText());
        foreach (var (action, actor) in new[] { ("field_purge_requested", "requester"), ("field_purged", "executor") })
        {
            var entry = Assert.Single(audit.EnumerateArray(), item => String(item, "action") == action);
            Assert.Equal(purgeId, entry.GetProperty("purgeRequestId").GetGuid());
            Assert.Equal("issue", String(entry, "typeId"));
            Assert.Equal("resolution", String(entry, "fieldId"));
            Assert.Equal(actor, String(entry, "actorSubject"));
            Assert.Equal(WorkspaceApiHost.Issuer, String(entry, "actorIssuer"));
            Assert.True(entry.GetProperty("recordedAt").GetDateTimeOffset() > DateTimeOffset.UnixEpoch);
        }

        Assert.DoesNotContain("erase-me", await StoredPurgeAudit(db, workspace));
    }

    [Fact]
    public async Task FailedResolutionPurgeRollsBackErasureAndTheSamePersonCanRetry()
    {
        await using var receiver = await WorkflowReceiver.Start();
        await using var host = fixture.OpenHost();
        var definition = Example("issue-tracker");
        var workspace = await Activate(host, definition, receiver);
        using var manager = host.As("manager", "issue-admins");
        using var editor = host.As("author", "issue-editors");
        using var steward = host.As("steward", "issue-purge-requesters", "issue-purge-executors");
        var document = DocumentUrl(workspace, await CreateDocument(editor, workspace, "issue",
            new { title = "Will be archived", resolution = "erase-me quoted value" }));
        await Transition(editor, document, "start", 1);
        var pending = await Write(editor, HttpMethod.Post, document + "/transitions/close",
            new { expectedRevision = 2 }, HttpStatusCode.Accepted);
        var check = await receiver.NextCheck();
        check.Response.SetResult(new WorkflowReceiver.Reply(200, false, "Rejected due to erase-me quoted value"));
        var attempts = document + "/attempts/" + pending.GetProperty("attemptId").GetGuid();
        var declined = await WaitForAttempt(editor, attempts, "declined");
        Assert.Contains("erase-me quoted value", String(declined, "reason"));
        await Write(editor, HttpMethod.Post, document + "/archive", new { expectedRevision = 2 }, HttpStatusCode.OK);
        await RetireResolution(manager, workspace, definition);
        var collection = $"/api/workspaces/{workspace}/field-purges";
        var request = new { typeId = "issue", fieldId = "resolution" };
        var requested = await Write(steward, HttpMethod.Post, collection, request, HttpStatusCode.Created);
        var execute = $"{collection}/{requested.GetProperty("purgeId").GetGuid()}/execute";
        await using var db = new NpgsqlConnection(fixture.ConnectionString);
        await db.OpenAsync();
        var before = await ResolutionCopies(db, workspace);
        Assert.All(before, count => Assert.True(count > 0));
        var metadata = await BusinessAuditMetadata(db, workspace);
        var audit = await StoredPurgeAudit(db, workspace);
        await using var install = new NpgsqlCommand("""
                                                    CREATE FUNCTION reject_field_purge_for_test() RETURNS trigger LANGUAGE plpgsql AS $$
                                                    BEGIN RAISE EXCEPTION 'injected audit fault'; END;
                                                    $$;
                                                    CREATE CONSTRAINT TRIGGER reject_field_purge AFTER INSERT ON workspace_history
                                                        DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW.action = 'field_purged')
                                                        EXECUTE FUNCTION reject_field_purge_for_test();
                                                    """, db);
        await install.ExecuteNonQueryAsync();
        try
        {
            await Error(await steward.PostAsync(execute, null), HttpStatusCode.InternalServerError);
            Assert.Equal(before, await ResolutionCopies(db, workspace));
            Assert.Equal(metadata, await BusinessAuditMetadata(db, workspace));
            Assert.Equal(audit, await StoredPurgeAudit(db, workspace));
            Assert.True(JsonElement.DeepEquals(requested,
                await Write(steward, HttpMethod.Post, collection, request, HttpStatusCode.OK)));
            var archived = await editor.GetFromJsonAsync<JsonElement>(document);
            Assert.Equal("erase-me quoted value", String(archived.GetProperty("fields"), "resolution"));
        }
        finally
        {
            await using var remove = new NpgsqlCommand("""
                                                       DROP TRIGGER reject_field_purge ON workspace_history;
                                                       DROP FUNCTION reject_field_purge_for_test();
                                                       """, db);
            await remove.ExecuteNonQueryAsync();
        }

        var executed = await Write(steward, HttpMethod.Post, execute, new { }, HttpStatusCode.OK);
        Assert.Equal("steward", String(executed.GetProperty("requestedBy"), "subject"));
        Assert.Equal("steward", String(executed.GetProperty("executedBy"), "subject"));
        Assert.All(await ResolutionCopies(db, workspace), count => Assert.Equal(0, count));
        Assert.Equal(metadata, await BusinessAuditMetadata(db, workspace));
        var redacted = await editor.GetFromJsonAsync<JsonElement>(attempts);
        Assert.Equal("receiver_declined", String(redacted, "reason"));
        Assert.Equal("declined", String(redacted, "status"));
        Assert.Equal(String(declined, "finishedAt"), String(redacted, "finishedAt"));
    }

    private static async Task<long[]> ResolutionCopies(NpgsqlConnection db, Guid workspace)
    {
        // Count each store separately so a missing fixture cannot make an erasure assertion pass.
        await using var query = new NpgsqlCommand("""
                                                  WITH issues AS (SELECT * FROM documents WHERE workspace_id = $1 AND type_id = 'issue')
                                                  SELECT ARRAY[
                                                      (SELECT count(*) FROM issues WHERE fields ? 'resolution'),
                                                      (SELECT count(*) FROM document_archives a JOIN issues USING(workspace_id,document_id) WHERE a.fields ? 'resolution'),
                                                      (SELECT count(*) FROM document_archives a JOIN issues USING(workspace_id,document_id) WHERE a.field_labels ? 'resolution'),
                                                      (SELECT count(*) FROM document_history h JOIN issues USING(workspace_id,document_id) WHERE h.fields ? 'resolution'),
                                                      (SELECT count(*) FROM document_history h JOIN issues USING(workspace_id,document_id) WHERE h.changes ? 'resolution'),
                                                      (SELECT count(*) FROM transition_attempts WHERE workspace_id = $1 AND type_id = 'issue'
                                                          AND (proposed_fields ? 'resolution' OR edits ? 'resolution' OR reason LIKE '%erase-me%'))
                                                  ]
                                                  """, db);
        query.Parameters.AddWithValue(workspace);
        return (long[])(await query.ExecuteScalarAsync())!;
    }

    private static async Task<string> BusinessAuditMetadata(NpgsqlConnection db, Guid workspace)
    {
        await using var query = new NpgsqlCommand("""
                                                  SELECT jsonb_agg(to_jsonb(h) - 'fields' - 'changes' - 'has_erased_changes' ORDER BY h.document_id, h.revision)::text
                                                  FROM document_history h WHERE h.workspace_id = $1
                                                  """, db);
        query.Parameters.AddWithValue(workspace);
        return (string)(await query.ExecuteScalarAsync())!;
    }

    private static async Task<string> StoredPurgeAudit(NpgsqlConnection db, Guid workspace)
    {
        await using var query = new NpgsqlCommand("""
                                                  SELECT jsonb_build_array(
                                                      (SELECT jsonb_agg(to_jsonb(h) ORDER BY h.id) FROM workspace_history h WHERE workspace_id = $1),
                                                      (SELECT jsonb_agg(to_jsonb(r) ORDER BY r.id) FROM field_purge_requests r WHERE workspace_id = $1))::text
                                                  """, db);
        query.Parameters.AddWithValue(workspace);
        return (string)(await query.ExecuteScalarAsync())!;
    }
}