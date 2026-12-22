using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task ArchivedIssueRedactionAndProjectDeletionSurviveRestart()
    {
        var redact = new { fieldId = "resolution", expectedRevision = 6 };
        var delete = new { expectedRevision = 2 };
        var redactKey = Guid.NewGuid();
        var deleteKey = Guid.NewGuid();
        await using var db = new NpgsqlConnection(fixture.ConnectionString);
        await db.OpenAsync();
        Guid workspace, issue, project, otherIssue;
        JsonElement redacted, deleted;
        await using (var receiver = await WorkflowReceiver.Start())
        await using (var host = fixture.OpenHost())
        {
            workspace = await Activate(host, Example("issue-tracker"), receiver);
            using var author = host.As("author", "issue-editors", "issue-restorers");
            using var records = host.As("records", "issue-redactors");
            using var custodian = host.As("custodian", "issue-deleters");
            project = await CreateDocument(author, workspace, "project", new { name = "Sensitive project name" });
            issue = await CreateDocument(author, workspace, "issue", new
            {
                title = "First report", project, resolution = "Private resolution before review"
            });
            otherIssue = await CreateDocument(author, workspace, "issue", new
            {
                title = "Independent issue", resolution = "Private resolution before review"
            });
            var issueUrl = DocumentUrl(workspace, issue);
            var projectUrl = DocumentUrl(workspace, project);
            await Error(await records.GetAsync(issueUrl), HttpStatusCode.Forbidden);
            await Error(await custodian.GetAsync(projectUrl), HttpStatusCode.Forbidden);
            await Error(
                await records.PostAsJsonAsync(issueUrl + "/redact",
                    new { fieldId = "resolution", expectedRevision = 1 }), HttpStatusCode.Conflict);
            await Error(await custodian.PostAsJsonAsync(projectUrl + "/delete", new { expectedRevision = 1 }),
                HttpStatusCode.Conflict);

            await Write(author, HttpMethod.Post, issueUrl + "/archive", new { expectedRevision = 1 },
                HttpStatusCode.OK);
            await Write(author, HttpMethod.Post, issueUrl + "/restore", new { expectedRevision = 2 },
                HttpStatusCode.OK);
            await Write(author, HttpMethod.Patch, issueUrl, new
            {
                expectedRevision = 3,
                fields = new { title = "Reviewed report", resolution = "Private resolution after review" }
            }, HttpStatusCode.OK);
            await Transition(author, issueUrl, "start", 4);
            var check = await Write(author, HttpMethod.Post, issueUrl + "/transitions/close",
                new { expectedRevision = 5 }, HttpStatusCode.Accepted);
            (await receiver.NextCheck()).Response.SetResult(new WorkflowReceiver.Reply(200, false,
                "Private resolution after review was quoted"));
            var attempt = issueUrl + "/attempts/" + check.GetProperty("attemptId").GetGuid();
            var declined = await WaitForAttempt(author, attempt, "declined");
            Assert.Contains("Private resolution", String(declined, "reason"));
            await Write(author, HttpMethod.Post, issueUrl + "/archive", new { expectedRevision = 5 },
                HttpStatusCode.OK);
            await Write(author, HttpMethod.Post, projectUrl + "/archive", new { expectedRevision = 1 },
                HttpStatusCode.OK);
            Assert.All(await RecordResolutionCopies(db, workspace, issue), count => Assert.True(count > 0));

            await Error(await author.PostAsJsonAsync(issueUrl + "/redact", redact), HttpStatusCode.Forbidden);
            await Error(await records.PostAsJsonAsync(projectUrl + "/delete", delete), HttpStatusCode.Forbidden);
            await Error(
                await records.PostAsJsonAsync(issueUrl + "/redact",
                    new { fieldId = "resolution", expectedRevision = 5 }),
                HttpStatusCode.Conflict, "stale_revision");
            redacted = await Write(records, HttpMethod.Post, issueUrl + "/redact", redact, HttpStatusCode.OK,
                redactKey);
            Assert.Equal(7, Revision(redacted));
            Assert.False(redacted.TryGetProperty("fields", out _));
            Assert.All(await RecordResolutionCopies(db, workspace, issue), count => Assert.Equal(0, count));
            var redactedReply = await author.GetFromJsonAsync<JsonElement>(attempt);
            Assert.Equal("declined", String(redactedReply, "status"));
            Assert.Equal("receiver_declined", String(redactedReply, "reason"));
            Assert.Equal(String(declined, "finishedAt"), String(redactedReply, "finishedAt"));

            var beforeDeletion = await author.GetFromJsonAsync<JsonElement>(issueUrl);
            Assert.Equal(project, beforeDeletion.GetProperty("fields").GetProperty("project").GetGuid());
            Assert.False(beforeDeletion.TryGetProperty("deletedReferences", out _));
            await Error(await custodian.PostAsJsonAsync(projectUrl + "/delete", new { expectedRevision = 1 }),
                HttpStatusCode.Conflict, "stale_revision");
            var deletes = await Task.WhenAll(
                Write(custodian, HttpMethod.Post, projectUrl + "/delete", delete, HttpStatusCode.OK, deleteKey),
                Write(custodian, HttpMethod.Post, projectUrl + "/delete", delete, HttpStatusCode.OK, deleteKey));
            deleted = deletes[0];
            Assert.True(JsonElement.DeepEquals(deleted, deletes[1]));
            Assert.Equal(3, Revision(deleted));
        }

        await using var restarted = fixture.OpenHost(false);
        using var editor = restarted.As("author", "issue-editors");
        using var reader = restarted.As("reporting", "issue-services");
        using var redactor = restarted.As("records", "issue-redactors");
        using var deleter = restarted.As("custodian", "issue-deleters");
        var source = DocumentUrl(workspace, issue);
        var target = DocumentUrl(workspace, project);
        Assert.True(JsonElement.DeepEquals(redacted,
            await Write(redactor, HttpMethod.Post, source + "/redact", redact, HttpStatusCode.OK, redactKey)));
        Assert.True(JsonElement.DeepEquals(deleted,
            await Write(deleter, HttpMethod.Post, target + "/delete", delete, HttpStatusCode.OK, deleteKey)));
        using var revoked = restarted.As("custodian", "issue-reviewers");
        await Error(await Send(revoked, HttpMethod.Post, target + "/delete", delete, deleteKey),
            HttpStatusCode.Forbidden);

        foreach (var path in new[]
                     { source, source + "/revisions/2", source + "/revisions/4", source + "/revisions/6" })
        {
            var view = await editor.GetFromJsonAsync<JsonElement>(path);
            Assert.Equal(project, view.GetProperty("fields").GetProperty("project").GetGuid());
            Assert.Equal("project", Assert.Single(view.GetProperty("deletedReferences").EnumerateArray()).GetString());
            Assert.DoesNotContain("resolution", view.GetRawText(), StringComparison.OrdinalIgnoreCase);
            var filtered = await reader.GetFromJsonAsync<JsonElement>(path);
            Assert.False(filtered.GetProperty("fields").TryGetProperty("project", out _));
            Assert.False(filtered.TryGetProperty("deletedReferences", out _));
            Assert.DoesNotContain(project.ToString(), filtered.GetRawText());
        }

        var history = await editor.GetFromJsonAsync<JsonElement>(source + "/history");
        Assert.DoesNotContain("Private resolution", history.GetRawText());
        Assert.Equal("First report", String(history.EnumerateArray().Single(e => Revision(e) == 4)
            .GetProperty("changes").GetProperty("title"), "oldValue"));
        Assert.Equal("redact", String(history.EnumerateArray().Last(), "action"));
        Assert.Equal("records", String(history.EnumerateArray().Last(), "actorSubject"));
        var independent =
            await editor.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, otherIssue) + "/revisions/1");
        Assert.Equal("Private resolution before review", String(independent.GetProperty("fields"), "resolution"));
        foreach (var path in new[] { target, target + "/history", target + "/revisions/1" })
            await Error(await editor.GetAsync(path), HttpStatusCode.NotFound);
        Assert.All(await RecordResolutionCopies(db, workspace, issue), count => Assert.Equal(0, count));
        await AssertDeletedProjectRows(db, workspace, issue, project);
        var next = await CreateDocument(editor, workspace, "project", new { name = "Next project" });
        Assert.Equal("PRJ-2",
            String(await editor.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, next)), "number"));

        using var auditor = restarted.As("auditor", "issue-audit-readers");
        var audit = await auditor.GetFromJsonAsync<JsonElement>($"/api/workspaces/{workspace}/history");
        foreach (var (action, document, type, number, actor) in new[]
                 {
                     ("archived_field_redacted", issue, "issue", "ISS-1", "records"),
                     ("archived_document_deleted", project, "project", "PRJ-1", "custodian")
                 })
        {
            var entry = Assert.Single(audit.EnumerateArray(), e => String(e, "action") == action);
            Assert.Equal(document, entry.GetProperty("documentId").GetGuid());
            Assert.Equal(type, String(entry, "typeId"));
            Assert.Equal(number, String(entry, "documentNumber"));
            Assert.Equal(document == issue ? "resolution" : null, String(entry, "fieldId"));
            Assert.Equal(actor, String(entry, "actorSubject"));
            Assert.Equal(WorkspaceApiHost.Issuer, String(entry, "actorIssuer"));
            Assert.True(entry.GetProperty("recordedAt").GetDateTimeOffset() > DateTimeOffset.UnixEpoch);
        }

        Assert.DoesNotContain("Private resolution", audit.GetRawText());
        Assert.DoesNotContain("Sensitive project name", audit.GetRawText());
    }

    private static async Task<long[]> RecordResolutionCopies(NpgsqlConnection db, Guid workspace, Guid issue)
    {
        await using var query = new NpgsqlCommand("""
                                                  SELECT ARRAY[
                                                      (SELECT count(*) FROM documents WHERE workspace_id=$1 AND document_id=$2 AND fields ? 'resolution'),
                                                      (SELECT count(*) FROM document_archives WHERE workspace_id=$1 AND document_id=$2 AND fields ? 'resolution'),
                                                      (SELECT count(*) FROM document_archives WHERE workspace_id=$1 AND document_id=$2 AND field_labels ? 'resolution'),
                                                      (SELECT count(*) FROM document_history WHERE workspace_id=$1 AND document_id=$2 AND fields ? 'resolution'),
                                                      (SELECT count(*) FROM document_history WHERE workspace_id=$1 AND document_id=$2 AND changes ? 'resolution'),
                                                      (SELECT count(*) FROM transition_attempts WHERE workspace_id=$1 AND document_id=$2
                                                          AND (reason LIKE '%Private resolution%' OR edits ? 'resolution' OR proposed_fields ? 'resolution'))]
                                                  """, db);
        query.Parameters.AddWithValue(workspace);
        query.Parameters.AddWithValue(issue);
        return (long[])(await query.ExecuteScalarAsync())!;
    }

    private static async Task AssertDeletedProjectRows(NpgsqlConnection db, Guid workspace, Guid issue, Guid project)
    {
        await using var query = new NpgsqlCommand("""
                                                  SELECT
                                                      EXISTS (SELECT FROM deleted_documents WHERE workspace_id=$1 AND document_id=$3 AND type_id='project' AND number='PRJ-1'),
                                                      EXISTS (SELECT FROM document_numbers WHERE workspace_id=$1 AND type_id='project' AND number='PRJ-1'),
                                                      (SELECT fields->>'project' FROM documents WHERE workspace_id=$1 AND document_id=$2),
                                                      (SELECT count(*) FROM documents WHERE workspace_id=$1 AND document_id=$3),
                                                      (SELECT count(*) FROM document_archives WHERE workspace_id=$1 AND document_id=$3),
                                                      (SELECT count(*) FROM document_history WHERE workspace_id=$1 AND document_id=$3)
                                                  """, db);
        query.Parameters.AddWithValue(workspace);
        query.Parameters.AddWithValue(issue);
        query.Parameters.AddWithValue(project);
        await using var rows = await query.ExecuteReaderAsync();
        Assert.True(await rows.ReadAsync());
        Assert.True(rows.GetBoolean(0));
        Assert.True(rows.GetBoolean(1));
        Assert.Equal(project.ToString(), rows.GetString(2));
        for (var column = 3; column <= 5; column++) Assert.Equal(0L, rows.GetInt64(column));
    }
}