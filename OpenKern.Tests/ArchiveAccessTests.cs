using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task ArchiveReadsAndHistoricalLabelsFollowCurrentDocumentAndFieldRights()
    {
        await using var host = fixture.OpenHost(false);
        var original = Example("issue-tracker");
        var workspace = await Activate(host, original);
        using var editor = host.As("steward", "issue-editors", "issue-admins");
        using var service = host.As("reporting", "issue-services");
        using var closer = host.As("former-reader", "issue-closers");
        var issue = await CreateDocument(editor, workspace, "issue",
            new { title = "Service request", resolution = "Restricted decision" });
        var url = DocumentUrl(workspace, issue);
        await Write(editor, HttpMethod.Post, url + "/archive", new { }, HttpStatusCode.OK);
        var capture = await service.GetFromJsonAsync<JsonElement>(url);
        var editorCapture = await editor.GetFromJsonAsync<JsonElement>(url);
        Assert.False(capture.GetProperty("fieldLabels").TryGetProperty("project", out _));
        Assert.Equal("Project", String(editorCapture.GetProperty("fieldLabels"), "project"));
        Assert.Equal("Restricted decision", String(capture.GetProperty("fields"), "resolution"));
        var closerCapture = await closer.GetFromJsonAsync<JsonNode>(url);
        Assert.False((bool)closerCapture!["capabilities"]!["canReadHistory"]!);
        Assert.True(capture.GetProperty("capabilities").GetProperty("canReadHistory").GetBoolean());
        var expected = JsonNode.Parse(capture.GetRawText())!;
        expected["capabilities"]!["canReadHistory"] = false;
        Assert.True(JsonNode.DeepEquals(expected, closerCapture));

        var candidate = original.DeepClone();
        var resolution = candidate["documentTypes"]!["issue"]!["fields"]!["resolution"]!;
        resolution["label"] = "Disposition";
        resolution["readRoles"] = new JsonArray("editor");
        candidate["roles"]!["closer"]!["documents"]!["issue"]!["actions"] = new JsonArray();
        var proposal = ProposalPath(workspace, await StageMigration(editor, workspace, candidate));
        await Write(editor, HttpMethod.Post, proposal + "/apply", new { }, HttpStatusCode.OK);

        foreach (var path in new[] { url, url + "/revisions/2", url + "/history" })
        {
            var filtered = await service.GetFromJsonAsync<JsonElement>(path);
            Assert.Contains("Service request", filtered.GetRawText());
            Assert.DoesNotContain("resolution", filtered.GetRawText(), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Restricted decision", filtered.GetRawText());
            Assert.DoesNotContain("Disposition", filtered.GetRawText());
            await Error(await closer.GetAsync(path), HttpStatusCode.Forbidden);
        }

        Assert.True(JsonElement.DeepEquals(editorCapture, await editor.GetFromJsonAsync<JsonElement>(url)));
    }

    [Fact]
    public async Task ArchiveAndRestoreReceiptsSurviveConcurrentRequestsAndLaterCycles()
    {
        var archiveKey = Guid.NewGuid();
        var archiveRequest = new { expectedRevision = 1 };
        var restoreRequest = new { expectedRevision = 2, state = "todo" };
        Guid restoreKey;
        Guid workspace, issue;
        JsonElement archived, restored;
        await using (var host = fixture.OpenHost(false))
        {
            workspace = await Activate(host, Example("issue-tracker"));
            using var editor = host.As("issuer", "issue-editors");
            using var records = host.As("records", "issue-restorers");
            issue = await CreateIssue(editor, workspace, "Archive and restore this issue twice");
            var url = DocumentUrl(workspace, issue);
            await Error(await records.PostAsJsonAsync(url + "/archive", archiveRequest), HttpStatusCode.Forbidden);
            await Error(await editor.PostAsJsonAsync(url + "/archive", new { expectedRevision = 0 }),
                HttpStatusCode.Conflict, "stale_revision");
            var concurrentArchives = await Task.WhenAll(
                Write(editor, HttpMethod.Post, url + "/archive", archiveRequest, HttpStatusCode.OK, archiveKey),
                Write(editor, HttpMethod.Post, url + "/archive", archiveRequest, HttpStatusCode.OK, archiveKey));
            archived = concurrentArchives[0];
            Assert.True(JsonElement.DeepEquals(archived, concurrentArchives[1]));
            Assert.Equal(2, Revision(archived));
            await Error(await records.PostAsJsonAsync(url + "/restore", new { expectedRevision = 1 }),
                HttpStatusCode.Conflict, "stale_revision");
            await Error(await records.PostAsJsonAsync(url + "/restore",
                new
                {
                    expectedRevision = 2, fields = new { title = "A visible field still requires edit permission" }
                }), HttpStatusCode.Forbidden);

            var keys = new[] { Guid.NewGuid(), Guid.NewGuid() };
            var race = await Task.WhenAll(Array.ConvertAll(keys, key =>
                Send(records, HttpMethod.Post, url + "/restore", restoreRequest, key)));
            using var winner = Assert.Single(race, reply => reply.StatusCode == HttpStatusCode.OK);
            using var losingResponse = Assert.Single(race, reply => reply.StatusCode == HttpStatusCode.Conflict);
            restored = await winner.Content.ReadFromJsonAsync<JsonElement>();
            restoreKey = keys[Array.IndexOf(race, winner)];
            Assert.Equal(3, Revision(restored));
            await Error(await Send(records, HttpMethod.Post, url + "/restore",
                    new { expectedRevision = 2, state = "inProgress" }, restoreKey), HttpStatusCode.Conflict,
                "request_id_reused");
            await Write(editor, HttpMethod.Post, url + "/archive", new { expectedRevision = 3 }, HttpStatusCode.OK);
        }

        await using var restarted = fixture.OpenHost(false);
        using var sameEditor = restarted.As("issuer", "issue-editors");
        using var sameRestorer = restarted.As("records", "issue-restorers");
        var path = DocumentUrl(workspace, issue);
        var replayArchive = await Write(sameEditor, HttpMethod.Post, path + "/archive", archiveRequest,
            HttpStatusCode.OK, archiveKey);
        var replayRestore = await Write(sameRestorer, HttpMethod.Post, path + "/restore", restoreRequest,
            HttpStatusCode.OK, restoreKey);
        Assert.True(JsonElement.DeepEquals(archived, replayArchive));
        Assert.True(JsonElement.DeepEquals(restored, replayRestore));
        Assert.True((await sameEditor.GetFromJsonAsync<JsonElement>(path)).GetProperty("archived").GetBoolean());
        var history = await sameEditor.GetFromJsonAsync<JsonElement>(path + "/history");
        Assert.Equal(new[] { "create", "archive", "restore", "archive" },
            history.EnumerateArray().Select(entry => String(entry, "action")));
        await Write(sameRestorer, HttpMethod.Post, path + "/restore", new { expectedRevision = 4 }, HttpStatusCode.OK);
        var live = await sameEditor.GetFromJsonAsync<JsonElement>(path);
        Assert.False(live.GetProperty("archived").GetBoolean());
        Assert.Equal("todo", String(live, "state"));
    }

    [Fact]
    public async Task ArchiveRequiresThePendingWorkflowAttemptToFinish()
    {
        await using var host = fixture.OpenHost(false);
        var workspace = await Activate(host, Example("issue-tracker"));
        using var editor = host.As("editor", "issue-editors");
        var issue = await CreateIssue(editor, workspace, "A checked transition is waiting");
        var path = DocumentUrl(workspace, issue);
        await Transition(editor, path, "start", 1);
        var pending = await Write(editor, HttpMethod.Post, path + "/transitions/close",
            new { expectedRevision = 2, fields = new { resolution = "Pending change" } }, HttpStatusCode.Accepted);

        var archive = new { expectedRevision = 2 };
        var retry = Guid.NewGuid();
        await Error(await Send(editor, HttpMethod.Post, path + "/archive", archive, retry),
            HttpStatusCode.Conflict, "transition_pending");
        var attempts = path + "/attempts/" + pending.GetProperty("attemptId").GetGuid();
        Assert.Equal("pending", String(await editor.GetFromJsonAsync<JsonElement>(attempts), "status"));
        Assert.Equal(2, (await editor.GetFromJsonAsync<JsonElement>(path + "/history")).GetArrayLength());
        await Write(editor, HttpMethod.Post, attempts + "/cancel", new { }, HttpStatusCode.OK);
        await Write(editor, HttpMethod.Post, path + "/archive", archive, HttpStatusCode.OK, retry);
        var snapshot = await editor.GetFromJsonAsync<JsonElement>(path);
        Assert.True(snapshot.GetProperty("archived").GetBoolean());
        Assert.Equal("inProgress", String(snapshot, "state"));
        Assert.False(snapshot.GetProperty("fields").TryGetProperty("resolution", out _));
    }
}
