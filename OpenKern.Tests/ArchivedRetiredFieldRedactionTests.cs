using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task RedactingOneRetiredFieldKeepsArchiveLabelsAndSurvivesRestore()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var workspace = await Activate(host, definition);
        using var editor = host.As("editor", "issue-editors");
        using var manager = host.As("manager", "issue-admins");
        using var redactor = host.As("records", "issue-redactors");
        using var restorer = host.As("restorer", "issue-restorers");
        var path = DocumentUrl(workspace, await CreateDocument(editor, workspace, "issue",
            new { title = "First case", resolution = "Original decision" }));
        await Write(editor, HttpMethod.Patch, path,
            new { expectedRevision = 1, fields = new { resolution = "Amended decision" } }, HttpStatusCode.OK);
        await Write(editor, HttpMethod.Post, path + "/archive", new { expectedRevision = 2 }, HttpStatusCode.OK);
        await Error(
            await redactor.PostAsJsonAsync(path + "/redact", new { fieldId = "invalid\0id", expectedRevision = 3 }),
            HttpStatusCode.BadRequest, "invalid_request");
        var other = DocumentUrl(workspace, await CreateDocument(editor, workspace, "issue",
            new { title = "Second case", resolution = "Keep this decision" }));
        await Write(editor, HttpMethod.Post, other + "/archive", new { expectedRevision = 1 }, HttpStatusCode.OK);

        var issue = definition["documentTypes"]!["issue"]!;
        issue["fields"]!["title"]!["label"] = "Subject";
        issue["workflow"]!["states"]!["todo"] = "Backlog";
        await RetireResolution(manager, workspace, definition);
        var request = new { expectedRevision = 3, fieldId = "resolution" };
        var key = Guid.NewGuid();
        var redaction = await Write(redactor, HttpMethod.Post, path + "/redact", request, HttpStatusCode.OK, key);
        Assert.Equal(4, Revision(redaction));
        var archived = await editor.GetFromJsonAsync<JsonElement>(path);
        var redactedRevision = await editor.GetFromJsonAsync<JsonElement>(path + "/revisions/4");
        foreach (var result in new[] { archived, redactedRevision })
        {
            Assert.True(result.GetProperty("archived").GetBoolean());
            Assert.Equal("To Do", String(result, "stateLabel"));
            Assert.Equal("Title", String(result.GetProperty("fieldLabels"), "title"));
            Assert.DoesNotContain("resolution", result.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal("redact", String(redactedRevision, "action"));
        Assert.Empty(redactedRevision.GetProperty("changes").EnumerateObject());

        await Write(restorer, HttpMethod.Post, path + "/restore", new { expectedRevision = 4 }, HttpStatusCode.OK);
        await Write(editor, HttpMethod.Post, path + "/archive", new { expectedRevision = 5 }, HttpStatusCode.OK);
        Assert.True(JsonElement.DeepEquals(redaction,
            await Write(redactor, HttpMethod.Post, path + "/redact", request, HttpStatusCode.OK, key)));
        var recaptured = await editor.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(6, Revision(recaptured));
        Assert.Equal("Backlog", String(recaptured, "stateLabel"));
        Assert.Equal("Subject", String(recaptured.GetProperty("fieldLabels"), "title"));
        Assert.DoesNotContain("resolution", recaptured.GetRawText(), StringComparison.OrdinalIgnoreCase);
        for (var revision = 1; revision <= 6; revision++)
        {
            var entry = await editor.GetFromJsonAsync<JsonElement>(path + $"/revisions/{revision}");
            Assert.DoesNotContain("resolution", entry.GetRawText(), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("First case", entry.GetRawText());
        }

        foreach (var otherPath in new[] { other, other + "/revisions/1", other + "/revisions/2" })
            Assert.Equal("Keep this decision",
                String((await editor.GetFromJsonAsync<JsonElement>(otherPath)).GetProperty("fields"), "resolution"));
    }
}