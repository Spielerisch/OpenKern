using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task FieldComparisonRejectsTheMergedDocumentAndHidesPrivatePreviewFailures()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var issue = definition["documentTypes"]!["issue"]!;
        issue["fields"]!["startDate"] = JsonNode.Parse("""{"label":"Start","type":"date","readRoles":["editor"]}""");
        issue["fields"]!["endDate"] = JsonNode.Parse("""{"label":"End","type":"date"}""");
        definition["roles"]!["receiver"]!["documents"]!["issue"]!["actions"]!.AsArray().Add("edit");
        var workspace = await Activate(host, definition);
        using var editor = host.As("owner", "issue-admins", "issue-editors");
        using var reviewer = host.As("service", "issue-reviewers", "issue-services");
        var id = await CreateDocument(editor, workspace, "issue",
            new { title = "Window", startDate = "2026-08-10", endDate = "2026-08-09" });
        var url = DocumentUrl(workspace, id);
        issue["fieldRules"] =
            JsonNode.Parse("""[{"field":"endDate","operator":"greaterThan","otherField":"startDate"}]""");
        var proposal = ProposalPath(workspace, await StageMigration(editor, workspace, definition));
        var full = await editor.GetFromJsonAsync<JsonElement>(proposal);
        Assert.False(full.GetProperty("ready").GetBoolean());
        Assert.Contains(Diagnostics(full), diagnostic => String(diagnostic, "code") == "field_comparison"
                                                         && diagnostic.GetProperty("documentId").GetGuid() == id);
        var limited = await reviewer.GetFromJsonAsync<JsonElement>(proposal);
        Assert.False(limited.GetProperty("ready").GetBoolean());
        Assert.Empty(Diagnostics(limited));
        Assert.DoesNotContain("2026-08-10", limited.GetRawText());
        await Write(editor, HttpMethod.Patch, url, new { fields = new { endDate = "2026-08-11" } }, HttpStatusCode.OK);
        await Write(editor, HttpMethod.Post, proposal + "/apply", new { }, HttpStatusCode.OK);
        using (var failure = await reviewer.PatchAsJsonAsync(url,
                   new { expectedRevision = 2, fields = new { endDate = "2026-08-01" } }))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, failure.StatusCode);
            var body = await failure.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("validation_failed", String(body, "code"));
            Assert.DoesNotContain("startDate", body.GetRawText());
        }

        await Error(
            await editor.PatchAsJsonAsync(url,
                new { expectedRevision = 2, fields = new { startDate = "2026-09-02", endDate = "2026-09-02" } }),
            HttpStatusCode.UnprocessableEntity, "field_comparison");
        Assert.Equal(2, (await editor.GetFromJsonAsync<JsonElement>(url + "/history")).GetArrayLength());
        await Write(editor, HttpMethod.Patch, url,
            new { expectedRevision = 2, fields = new { startDate = "2026-09-02", endDate = "2026-09-03" } },
            HttpStatusCode.OK);
        var saved = await editor.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal(3, Revision(saved));
        Assert.Equal("2026-09-03", String(saved.GetProperty("fields"), "endDate"));
    }
}