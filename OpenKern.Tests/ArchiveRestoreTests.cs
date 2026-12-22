using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task ArchiveInReviewSurvivesTheStateMigrationUntilAnAuthorizedRestore()
    {
        Guid workspace, archivedId, activeId;
        JsonElement archived, archiveRevision;
        (string Snapshot, string DocumentVersion) archivedStorage;
        await using (var host = fixture.OpenHost(false))
        {
            var definition = Example("issue-tracker");
            workspace = await Activate(host, definition);
            using var owner = host.As("lukas", "issue-admins", "issue-editors");
            using var archivist = host.As("archivist", "issue-editors");
            archivedId = await IssueInReview(owner, workspace);
            activeId = await IssueInReview(owner, workspace);
            var archivedUrl = DocumentUrl(workspace, archivedId);
            var activeUrl = DocumentUrl(workspace, activeId);
            await Write(owner, HttpMethod.Patch, activeUrl, new { fields = new { resolution = "Reviewed" } },
                HttpStatusCode.OK);

            var receipt = await Write(archivist, HttpMethod.Post, archivedUrl + "/archive",
                new { expectedRevision = 3 }, HttpStatusCode.OK);
            Assert.Equal(4, Revision(receipt));
            archived = await owner.GetFromJsonAsync<JsonElement>(archivedUrl);
            Assert.True(archived.GetProperty("archived").GetBoolean());
            Assert.Equal(archivedId, archived.GetProperty("documentId").GetGuid());
            Assert.Equal("ISS-1", String(archived, "number"));
            Assert.Equal("inReview", String(archived, "state"));
            Assert.Equal("In Review", String(archived, "stateLabel"));
            Assert.Equal("Title", String(archived.GetProperty("fieldLabels"), "title"));
            Assert.Equal("Confidential review title", String(archived.GetProperty("fields"), "title"));
            archiveRevision = await owner.GetFromJsonAsync<JsonElement>(archivedUrl + "/revisions/4");
            Assert.Equal("archive", String(archiveRevision, "action"));
            Assert.Equal("archivist", String(archiveRevision, "actorSubject"));
            Assert.Equal("In Review", String(archiveRevision, "stateLabel"));
            archivedStorage = await ReadStoredArchive(workspace, archivedId, 4);

            await Error(await owner.PatchAsJsonAsync(archivedUrl, new { fields = new { title = "Change" } }),
                HttpStatusCode.Conflict, "document_archived");
            await Error(await owner.PostAsJsonAsync(archivedUrl + "/transitions/resume", new { }),
                HttpStatusCode.Conflict, "document_archived");

            var candidate = RenameReview(definition);
            var fields = candidate["documentTypes"]!["issue"]!["fields"]!;
            fields["title"]!["label"] = "Issue summary";
            fields["resolution"]!["required"] = true;
            fields["approvalNote"] =
                JsonNode.Parse(
                    """{"type":"text","label":"Approval note","readStates":["awaitingApproval"],"editStates":["awaitingApproval"]}""");
            var proposal = ProposalPath(workspace, await StageMigration(owner, workspace, candidate));
            var preview = await owner.GetFromJsonAsync<JsonElement>(proposal);
            var needsMapping = Assert.Single(Diagnostics(preview));
            Assert.Equal(activeId, needsMapping.GetProperty("documentId").GetGuid());
            Assert.Equal("state_mapping_required", String(needsMapping, "code"));
            await SaveReviewMapping(owner, proposal);
            var ready = await owner.GetFromJsonAsync<JsonElement>(proposal);
            Assert.True(ready.GetProperty("ready").GetBoolean());
            Assert.Equal(activeId, Assert.Single(Diagnostics(ready)).GetProperty("documentId").GetGuid());
            await Write(owner, HttpMethod.Post, proposal + "/apply", new { }, HttpStatusCode.OK);
            Assert.Equal("awaitingApproval", String(await owner.GetFromJsonAsync<JsonElement>(activeUrl), "state"));
        }

        await using var restarted = fixture.OpenHost(false);
        using var editor = restarted.As("archivist", "issue-editors");
        using var restorer = restarted.As("records", "issue-restorers");
        using var corrector = restarted.As("restoration-steward", "issue-restorers", "issue-editors");
        var path = DocumentUrl(workspace, archivedId);
        var restore = new
            { expectedRevision = 4, state = "awaitingApproval", fields = new { resolution = "Ready for approval" } };
        Assert.True(JsonElement.DeepEquals(archived, await editor.GetFromJsonAsync<JsonElement>(path)));
        Assert.True(JsonElement.DeepEquals(archiveRevision,
            await editor.GetFromJsonAsync<JsonElement>(path + "/revisions/4")));
        await Error(await editor.PostAsJsonAsync(path + "/restore", restore), HttpStatusCode.Forbidden);
        await Error(await restorer.PostAsJsonAsync(path + "/restore", restore), HttpStatusCode.Forbidden);
        await Error(
            await corrector.PostAsJsonAsync(path + "/restore", new { restore.expectedRevision, restore.fields }),
            HttpStatusCode.UnprocessableEntity, "invalid_restore_state");
        await Error(await corrector.PostAsJsonAsync(path + "/restore", new { state = "unknown", restore.fields }),
            HttpStatusCode.UnprocessableEntity, "invalid_restore_state");
        await Error(await corrector.PostAsJsonAsync(path + "/restore", new { restore.expectedRevision, restore.state }),
            HttpStatusCode.UnprocessableEntity, "required_field");
        Assert.True(JsonElement.DeepEquals(archived, await editor.GetFromJsonAsync<JsonElement>(path)));
        Assert.Equal(4, (await editor.GetFromJsonAsync<JsonElement>(path + "/history")).GetArrayLength());
        Assert.Equal(archivedStorage, await ReadStoredArchive(workspace, archivedId, 4));

        await Error(await editor.GetAsync(path + "/restore-form"), HttpStatusCode.Forbidden);
        var restoreForm = await restorer.GetFromJsonAsync<DocumentRestoreForm>(path + "/restore-form");
        Assert.Null(restoreForm!.SelectedState);
        Assert.Equal(4, restoreForm.Revision);
        Assert.Contains("awaitingApproval", restoreForm.States.Keys);
        Assert.DoesNotContain("inReview", restoreForm.States.Keys);
        Assert.Empty(
            (await restorer.GetFromJsonAsync<DocumentRestoreForm>(path + "/restore-form?state=awaitingApproval"))!
            .CorrectionFields);
        var corrections =
            await corrector.GetFromJsonAsync<DocumentRestoreForm>(path + "/restore-form?state=awaitingApproval");
        Assert.Equal("awaitingApproval", corrections!.SelectedState);
        Assert.Contains(corrections.CorrectionFields, f => f.FieldId == "resolution" && f.Required);
        Assert.Contains(corrections.CorrectionFields, f => f.FieldId == "approvalNote");
        Assert.DoesNotContain("approvalNote", archived.GetProperty("fieldLabels").GetRawText());
        var archive =
            await corrector.GetFromJsonAsync<ArchivePage>(
                $"/api/workspaces/{workspace}/documents/archive?typeId=issue");
        var row = Assert.Single(archive!.Items);
        Assert.Equal(archivedId, row.DocumentId);
        Assert.Equal("ISS-1", row.Number);
        Assert.Equal("Confidential review title", row.Label);
        Assert.Equal("In Review", row.StateLabel);

        var restored = await Write(corrector, HttpMethod.Post, path + "/restore", restore, HttpStatusCode.OK);
        Assert.Equal(5, Revision(restored));
        var current = await corrector.GetFromJsonAsync<JsonElement>(path);
        Assert.False(current.GetProperty("archived").GetBoolean());
        Assert.Equal(archivedId, current.GetProperty("documentId").GetGuid());
        Assert.Equal(String(archived, "number"), String(current, "number"));
        Assert.Equal("awaitingApproval", String(current, "state"));
        Assert.Equal("Ready for approval", String(current.GetProperty("fields"), "resolution"));
        var history = await corrector.GetFromJsonAsync<JsonElement>(path + "/history");
        Assert.Equal(5, history.GetArrayLength());
        var entry = history[4];
        Assert.Equal("restore", String(entry, "action"));
        Assert.Null(String(entry, "transactionId"));
        Assert.Equal("inReview", String(entry, "fromState"));
        Assert.Equal("awaitingApproval", String(entry, "toState"));
        Assert.Equal(WorkspaceApiHost.Issuer, String(entry, "actorIssuer"));
        Assert.Equal("restoration-steward", String(entry, "actorSubject"));
        Assert.Equal("Ready for approval", String(entry.GetProperty("changes").GetProperty("resolution"), "newValue"));
        Assert.True(JsonElement.DeepEquals(archiveRevision,
            await corrector.GetFromJsonAsync<JsonElement>(path + "/revisions/4")));
        var restoredStorage = await ReadStoredArchive(workspace, archivedId, 4);
        Assert.Equal(archivedStorage.Snapshot, restoredStorage.Snapshot);
        Assert.NotEqual(archivedStorage.DocumentVersion, restoredStorage.DocumentVersion);
        await Transition(corrector, path, "resume", 5);
    }

    private async Task<(string Snapshot, string DocumentVersion)> ReadStoredArchive(Guid workspace, Guid document,
        long revision)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        // xmin also changes on a rewrite with identical values.
        await using var command = new NpgsqlCommand("""
                                                    SELECT a.xmin::text || ':' || to_jsonb(a)::text, d.xmin::text
                                                    FROM document_archives AS a
                                                    JOIN documents AS d USING (workspace_id, document_id)
                                                    WHERE a.workspace_id = $1 AND a.document_id = $2 AND a.revision = $3
                                                    """, connection);
        command.Parameters.AddWithValue(workspace);
        command.Parameters.AddWithValue(document);
        command.Parameters.AddWithValue(revision);
        await using var rows = await command.ExecuteReaderAsync();
        Assert.True(await rows.ReadAsync());
        return (rows.GetString(0), rows.GetString(1));
    }
}