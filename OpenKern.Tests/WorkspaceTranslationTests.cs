using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task WorkspaceTranslationsAreVersionedMergedAndResolvedPerLabel()
    {
        await using var host = fixture.OpenHost();
        var source = Example("issue-tracker");
        source.AsObject().Remove("translations");
        source.AsObject().Remove("defaultLanguage");
        var workspace = await Activate(host, source);
        var url = DefinitionUrl(workspace);
        using var admin = host.As("admin", "issue-admins");
        using var reviewer = host.As("reviewer", "issue-reviewers");
        using var editor = host.As("editor", "issue-editors");
        await Error(await editor.GetAsync(url + "/labels?language=de"), HttpStatusCode.Forbidden);
        await Error(await reviewer.GetAsync(url + "/labels?language=de-u"), HttpStatusCode.BadRequest,
            "invalid_language");

        var candidate = Example("issue-tracker");
        candidate["translations"]!["de-CH"] = JsonNode.Parse("""{"label":"Schweizer Vorgänge"}""");
        var first = await StageMigration(admin, workspace, candidate);
        var secondCandidate = source.DeepClone();
        secondCandidate["translations"] = JsonNode.Parse("""
                                                         {"de":{"roles":{"closer":"Abschluss"},"views":{"openIssues":"Offene Vorgänge"},
                                                         "documentTypes":{"issue":{"fields":{"title":"Titel"}}}}}
                                                         """);
        var second = await StageMigration(admin, workspace, secondCandidate);
        var competing = source.DeepClone();
        competing["translations"] =
            JsonNode.Parse("""{"de":{"documentTypes":{"issue":{"transitions":{"close":"Beenden"}}}}}""");
        var conflict = await StageMigration(admin, workspace, competing);

        async Task<JsonElement> Labels(HttpClient client, string language)
        {
            return await client.GetFromJsonAsync<JsonElement>(url + "/labels" + language);
        }

        static JsonElement Issue(JsonElement result)
        {
            return result.GetProperty("labels").GetProperty("documentTypes").GetProperty("issue");
        }

        Assert.Equal("Close", String(Issue(await Labels(reviewer, "?language=de")).GetProperty("transitions"), "close"));
        await Write(admin, HttpMethod.Post, ProposalPath(workspace, first) + "/apply", new { }, HttpStatusCode.OK);
        await Write(admin, HttpMethod.Post, ProposalPath(workspace, second) + "/apply", new { }, HttpStatusCode.OK);
        await Error(await admin.PostAsJsonAsync(ProposalPath(workspace, conflict) + "/apply", new { }),
            HttpStatusCode.Conflict);
        var localized = await Labels(reviewer, "?language=DE-ch");
        var labels = localized.GetProperty("labels");
        Assert.Equal(3, localized.GetProperty("version").GetInt32());
        Assert.Equal("en", String(localized, "defaultLanguage"));
        Assert.Equal("Schweizer Vorgänge", String(labels, "label"));
        Assert.Equal("Abschluss", String(labels.GetProperty("roles"), "closer"));
        Assert.Equal("Offene Vorgänge", String(labels.GetProperty("views"), "openIssues"));
        Assert.Equal("Titel", String(Issue(localized).GetProperty("fields"), "title"));
        Assert.Equal("Schließen", String(Issue(localized).GetProperty("transitions"), "close"));
        Assert.Equal("In Review", String(Issue(localized).GetProperty("states"), "inReview"));
        Assert.Equal("Close", String(Issue(await Labels(reviewer, "")).GetProperty("transitions"), "close"));
        Assert.Equal("Close", String(Issue(await Labels(reviewer, "?language=fr")).GetProperty("transitions"), "close"));
        var export = await reviewer.GetFromJsonAsync<JsonElement>(url + "/export");
        Assert.True(export.GetProperty("translations").TryGetProperty("de-CH", out _));
        Assert.Equal("Schließen", String(export.GetProperty("translations").GetProperty("de")
            .GetProperty("documentTypes")
            .GetProperty("issue").GetProperty("transitions"), "close"));
        Assert.Equal("Close", String(export.GetProperty("documentTypes").GetProperty("issue").GetProperty("workflow")
            .GetProperty("transitions").GetProperty("close"), "label"));
    }

    [Fact]
    public async Task SharedViewTranslationsFollowRowFieldAndTransitionPermissions()
    {
        await using var host = fixture.OpenHost();
        var definition = Example("issue-tracker");
        definition["views"]!["openIssues"]!["columns"] = new JsonArray("title", "resolution");
        definition["translations"]!["de"]!["documentTypes"]!["issue"]!["fields"] =
            JsonNode.Parse("""{"title":"Titel","resolution":"Lösung"}""");
        var workspace = await Activate(host, definition);
        using var editor = host.As("writer", "issue-editors");
        using var author = host.As("writer", "issue-authors");
        using var closer = host.As("closer", "issue-closers");
        var document = await CreateDocument(editor, workspace, "issue",
            new { title = "Original title", resolution = "Fixed" });
        await Transition(editor, DocumentUrl(workspace, document), "start", 1);
        var view = $"/api/workspaces/{workspace}/views/run?viewId=openIssues";
        Assert.False((await closer.GetFromJsonAsync<JsonElement>(view)).TryGetProperty("labels", out _));
        var page = await closer.GetFromJsonAsync<JsonElement>(view + "&language=de-AT");
        var type = page.GetProperty("labels").GetProperty("documentType");
        Assert.Equal("Schließen", String(type.GetProperty("transitions"), "close"));
        Assert.Single(type.GetProperty("transitions").EnumerateObject());
        Assert.Equal("In Bearbeitung", String(type.GetProperty("states"), "inProgress"));
        Assert.Equal("Lösung", String(type.GetProperty("fields"), "resolution"));
        Assert.Equal("Original title", String(page.GetProperty("items")[0].GetProperty("fields"), "title"));
        var restricted = await author.GetFromJsonAsync<JsonElement>(view + "&language=de");
        var restrictedType = restricted.GetProperty("labels").GetProperty("documentType");
        Assert.Equal("Titel", String(restrictedType.GetProperty("fields"), "title"));
        Assert.False(restrictedType.GetProperty("fields").TryGetProperty("resolution", out _));
        Assert.Empty(restrictedType.GetProperty("transitions").EnumerateObject());
        Assert.False(restrictedType.GetProperty("states").TryGetProperty("inReview", out _));
    }
}