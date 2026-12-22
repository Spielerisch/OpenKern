using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task RetiredReferencePoliciesStillBlockOrMarkLinksAcrossHistory()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        const string blocker = "related/project.v1";
        var fields = definition["documentTypes"]!["issue"]!["fields"]!.AsObject();
        fields[blocker] = JsonNode.Parse("""{"label":"Related project","type":"reference","targetType":"project"}""");
        var workspace = await Activate(host, definition);
        using var editor = host.As("editor", "issue-editors");
        using var manager = host.As("manager", "issue-admins");
        using var custodian = host.As("custodian", "issue-deleters", "issue-redactors");
        var first = await CreateDocument(editor, workspace, "project", new { name = "First" });
        var second = await CreateDocument(editor, workspace, "project", new { name = "Second" });
        var issue = await CreateDocument(editor, workspace, "issue", new Dictionary<string, string>
            { ["title"] = first.ToString(), ["project"] = first.ToString(), [blocker] = second.ToString() });
        var source = DocumentUrl(workspace, issue);
        await Write(editor, HttpMethod.Patch, source, new { expectedRevision = 1, fields = new { project = second } },
            HttpStatusCode.OK);
        await Write(editor, HttpMethod.Post, source + "/archive", new { expectedRevision = 2 }, HttpStatusCode.OK);
        fields.Remove("project");
        foreach (var view in definition["views"]!.AsObject()) view.Value!["card"]!.AsObject().Remove("group");
        fields.Remove(blocker);
        var proposal = await StageMigration(manager, workspace, definition);
        await Write(manager, HttpMethod.Post, ProposalPath(workspace, proposal) + "/apply", new { }, HttpStatusCode.OK);

        foreach (var id in new[] { first, second })
            await Write(editor, HttpMethod.Post, DocumentUrl(workspace, id) + "/archive", new { expectedRevision = 1 },
                HttpStatusCode.OK);
        var deleteSecond = DocumentUrl(workspace, second) + "/delete";
        await Error(await custodian.PostAsJsonAsync(deleteSecond, new { expectedRevision = 2 }),
            HttpStatusCode.Conflict, "deletion_blocked");
        await Write(custodian, HttpMethod.Post, DocumentUrl(workspace, first) + "/delete", new { expectedRevision = 2 },
            HttpStatusCode.OK);

        var change = (await editor.GetFromJsonAsync<JsonElement>(source + "/revisions/2")).GetProperty("changes")
            .GetProperty("project");
        Assert.True(change.GetProperty("oldTargetDeleted").GetBoolean());
        Assert.False(change.TryGetProperty("newTargetDeleted", out _));
        var captured = await editor.GetFromJsonAsync<JsonElement>(source);
        Assert.False(captured.TryGetProperty("deletedReferences", out _));

        await Write(custodian, HttpMethod.Post, source + "/redact", new { fieldId = blocker, expectedRevision = 3 },
            HttpStatusCode.OK);
        await Write(custodian, HttpMethod.Post, deleteSecond, new { expectedRevision = 2 }, HttpStatusCode.OK);
        captured = await editor.GetFromJsonAsync<JsonElement>(source);
        Assert.Equal(first.ToString(), String(captured.GetProperty("fields"), "title"));
        Assert.Equal(second, captured.GetProperty("fields").GetProperty("project").GetGuid());
        Assert.Equal("project", Assert.Single(captured.GetProperty("deletedReferences").EnumerateArray()).GetString());
        var history = await editor.GetFromJsonAsync<JsonElement>(source + "/history");
        change = history.EnumerateArray().Single(r => Revision(r) == 2).GetProperty("changes").GetProperty("project");
        Assert.True(change.GetProperty("oldTargetDeleted").GetBoolean());
        Assert.True(change.GetProperty("newTargetDeleted").GetBoolean());
        var page = await editor.GetFromJsonAsync<JsonElement>(source + "/history/page?revision=2");
        Assert.Empty(page.GetProperty("referenceLabels").EnumerateObject());
        Assert.DoesNotContain("Related project", page.GetRawText());
        Assert.Contains("project", page.GetProperty("referenceFields").EnumerateArray().Select(v => v.GetString()));
        Assert.DoesNotContain("title", page.GetProperty("referenceFields").EnumerateArray().Select(v => v.GetString()));
        Assert.Equal(first,
            page.GetProperty("revisions")[0].GetProperty("changes").GetProperty("project")
                .GetProperty("oldDeletedIds")[0].GetGuid());
    }
}