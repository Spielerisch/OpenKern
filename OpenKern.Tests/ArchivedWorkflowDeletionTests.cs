using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task DeletingAnArchivedIssueErasesItsWorkflowAndReleasesItsUniqueValue()
    {
        await using var receiver = await WorkflowReceiver.Start(true);
        await using var host = fixture.OpenHost();
        var definition = Example("issue-tracker");
        definition["documentTypes"]!["issue"]!["unique"] = JsonNode.Parse("""[["title"]]""");
        definition["roles"]!["deleter"]!["documents"]!["issue"] = JsonNode.Parse("""{"actions":["deleteArchived"]}""");
        var workspace = await Activate(host, definition, receiver);
        using var editor = host.As("editor", "issue-editors");
        using var eraser = host.As("custodian", "issue-deleters");
        var doc = await CreateIssue(editor, workspace, "Reserved title");
        var url = DocumentUrl(workspace, doc);
        await Transition(editor, url, "start", 1);
        var staged = await Write(editor, HttpMethod.Post, url + "/transitions/close",
            new { expectedRevision = 2, fields = new { resolution = "Closed with evidence" } },
            HttpStatusCode.Accepted);
        var attempt = staged.GetProperty("attemptId").GetGuid();
        var check = await receiver.NextCheck();
        check.Response.SetResult(new WorkflowReceiver.Reply(200, true));
        var notification = await receiver.NextNotificationRequest();
        Assert.Equal(doc, notification.Envelope.GetProperty("documentId").GetGuid());

        await using var db = new NpgsqlConnection(fixture.ConnectionString);
        await db.OpenAsync();
        await using var rows = new NpgsqlCommand("""
                                                 SELECT ARRAY[
                                                     (SELECT count(*) FROM transition_attempts WHERE workspace_id = $1 AND document_id = $2),
                                                     (SELECT count(*) FROM transition_checks WHERE attempt_id = $3),
                                                     (SELECT count(*) FROM revision_notifications WHERE workspace_id = $1 AND document_id = $2),
                                                     (SELECT count(*) FROM document_unique_values WHERE workspace_id = $1 AND document_id = $2)
                                                 ]
                                                 """, db);
        rows.Parameters.AddWithValue(workspace);
        rows.Parameters.AddWithValue(doc);
        rows.Parameters.AddWithValue(attempt);
        await Write(editor, HttpMethod.Post, url + "/archive", new { expectedRevision = 3 }, HttpStatusCode.OK);
        Assert.All((long[])(await rows.ExecuteScalarAsync())!, count => Assert.Equal(1, count));
        await Write(eraser, HttpMethod.Post, url + "/delete", new { expectedRevision = 4 }, HttpStatusCode.OK);
        notification.Response.SetResult(204);
        Assert.All((long[])(await rows.ExecuteScalarAsync())!, count => Assert.Equal(0, count));
        await Error(await editor.GetAsync(url + "/attempts/" + attempt), HttpStatusCode.NotFound);
        using var service = host.As("purchasing", "issue-services");
        await Error(await service.GetAsync($"/api/workspaces/{workspace}/checks/{check.Id}"), HttpStatusCode.NotFound);
        var replacement = await CreateIssue(editor, workspace, "Reserved title");
        var readback = await editor.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, replacement));
        Assert.Equal("ISS-2", String(readback, "number"));
    }
}