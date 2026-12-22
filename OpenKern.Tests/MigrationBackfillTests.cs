using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using BlazorBlueprint.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenKern.Client.Components.WorkspacesAndDefinitions.DefinitionProposals.Components;
using OpenKern.Client.Components.WorkspacesAndDefinitions.DefinitionProposals.DataAccess;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task RequiredFieldBackfillPreviewsAndCommitsOnlyStillMissingActiveValues()
    {
        await using var host = fixture.OpenHost(false);
        var original = Example("issue-tracker");
        var workspace = await Activate(host, original);
        using var owner = host.As("steward", "issue-admins", "issue-editors");
        using var config = host.As("config", "issue-admins");
        var mapped = await IssueInReview(owner, workspace);
        var filled = await CreateDocument(owner, workspace, "issue", new { title = "Assigned", assignee = "maya" });
        var edited = await CreateIssue(owner, workspace, "Assigned after preview");
        var archive = await CreateIssue(owner, workspace, "Archived");
        await Write(owner, HttpMethod.Post, DocumentUrl(workspace, archive) + "/archive", new { expectedRevision = 1 }, HttpStatusCode.OK);

        var candidate = RenameReview(original);
        candidate["documentTypes"]!["issue"]!["fields"]!["assignee"]!["required"] = true;
        var id = await StageMigration(owner, workspace, candidate);
        var path = ProposalPath(workspace, id);
        await SaveReviewMapping(owner, path);

        using var api = host.As("steward", "issue-admins", "issue-editors");
        api.BaseAddress = new Uri(api.BaseAddress!, "api/");
        var client = new InitialProposalClient(api);
        var before = await client.PreviewAsync(workspace, id, default);
        Assert.False(before.Ready);
        var rule = new FieldBackfill("issue", "assignee", JsonSerializer.SerializeToElement("triage"));
        await client.BackfillAsync(workspace, before, rule, default);
        var stale = await Assert.ThrowsAsync<HttpRequestException>(() => client.BackfillAsync(workspace, before, rule, default));
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        var preview = await client.PreviewAsync(workspace, id, default);
        Assert.True(preview.Ready);
        Assert.Equal(new[] { mapped, edited }.Order(), preview.Diagnostics.Where(d => d.Code == "field_backfilled").Select(d => d.DocumentId).Order());
        Assert.False((await owner.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, mapped))).GetProperty("fields").TryGetProperty("assignee", out _));
        var limited = await config.GetFromJsonAsync<JsonElement>(path);
        Assert.Empty(Diagnostics(limited));
        await Error(await config.PostAsJsonAsync(path + "/apply", new { }), HttpStatusCode.Forbidden);

        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        var services = new ServiceCollection().AddLogging().AddSingleton(client);
        services.AddBlazorBlueprintComponents();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var markup = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<MigrationBackfills>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                ["Active"] = original.AsObject(), ["Preview"] = preview, ["WorkspaceId"] = workspace, ["CanEdit"] = true
            }))).ToHtmlString());
        Assert.Contains("triage", markup);
        Assert.Contains("Preview backfill", markup);

        await Write(owner, HttpMethod.Patch, DocumentUrl(workspace, edited), new { fields = new { assignee = "lukas" } }, HttpStatusCode.OK);
        var late = await CreateIssue(owner, workspace, "Created after preview");
        await client.ApplyAsync(workspace, preview, default);
        Task<JsonElement> Get(HttpClient actor, Guid document) =>
            actor.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, document));
        var result = await Get(owner, mapped);
        Assert.Equal("awaitingApproval", String(result, "state"));
        Assert.Equal("triage", String(result.GetProperty("fields"), "assignee"));
        Assert.Equal(4, Revision(result));
        var revision = await owner.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, mapped) + "/revisions/4");
        Assert.Equal("triage", String(revision.GetProperty("changes").GetProperty("assignee"), "newValue"));
        Assert.Equal(1, Revision(await Get(owner, filled)));
        Assert.Equal("lukas", String((await Get(owner, edited)).GetProperty("fields"), "assignee"));
        Assert.Equal("triage", String((await Get(owner, late)).GetProperty("fields"), "assignee"));
        Assert.False((await Get(owner, archive)).GetProperty("fields").TryGetProperty("assignee", out _));
    }

    [Fact]
    public async Task ReferenceBackfillRechecksTargetsAndCorrectionsClearSavedValues()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var workspace = await Activate(host, definition);
        using var owner = host.As("steward", "issue-admins", "issue-editors");
        using var reviewer = host.As("reviewer", "issue-reviewers");
        var issue = await CreateIssue(owner, workspace, "Needs a project");
        var project = await CreateDocument(owner, workspace, "project", new { name = "First project" });
        var field = definition["documentTypes"]!["issue"]!["fields"]!["project"]!;
        field["required"] = true;
        var path = ProposalPath(workspace, await StageMigration(owner, workspace, definition));
        using var saved = await owner.PutAsJsonAsync(path + "/backfills", new { typeId = "issue", fieldId = "project", value = project });
        saved.EnsureSuccessStatusCode();
        Assert.True((await owner.GetFromJsonAsync<JsonElement>(path)).GetProperty("ready").GetBoolean());
        var limited = await reviewer.GetFromJsonAsync<JsonElement>(path);
        Assert.DoesNotContain(project.ToString(), limited.GetRawText());
        Assert.DoesNotContain(issue.ToString(), limited.GetRawText());
        await Write(owner, HttpMethod.Post, DocumentUrl(workspace, project) + "/archive", new { expectedRevision = 1 }, HttpStatusCode.OK);
        var blocked = await BlockedProblem(owner, path);
        Assert.Contains(Diagnostics(blocked), d => String(d, "code") == "invalid_reference");
        Assert.Equal(1, Revision(await owner.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, issue))));
        using var corrected = await owner.PutAsJsonAsync(path, definition);
        corrected.EnsureSuccessStatusCode();
        var preview = await owner.GetFromJsonAsync<JsonElement>(path);
        Assert.Empty(preview.GetProperty("backfills").EnumerateArray());
        Assert.False(preview.GetProperty("ready").GetBoolean());
        var replacement = await CreateDocument(owner, workspace, "project", new { name = "Current project" });
        using var replaced = await owner.PutAsJsonAsync(path + "/backfills", new { typeId = "issue", fieldId = "project", value = replacement });
        replaced.EnsureSuccessStatusCode();
        await Write(owner, HttpMethod.Post, path + "/apply", new { }, HttpStatusCode.OK);
        var result = await owner.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, issue));
        Assert.Equal(replacement, result.GetProperty("fields").GetProperty("project").GetGuid());
    }

    [Fact]
    public async Task BackfillValidatesProjectedUniquenessAndPersistsReservations()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var type = definition["documentTypes"]!["issue"]!;
        type["unique"] = JsonNode.Parse("""[["assignee"]]""");
        var workspace = await Activate(host, definition);
        using var owner = host.As("steward", "issue-admins", "issue-editors");
        var missing = await CreateIssue(owner, workspace, "Needs owner");
        await CreateDocument(owner, workspace, "issue", new { title = "Assigned", assignee = "maya" });
        type["fields"]!["assignee"]!["required"] = true;
        type["fields"]!["verified"] = JsonNode.Parse("""{"type":"boolean","label":"Verified","required":true}""");
        var path = ProposalPath(workspace, await StageMigration(owner, workspace, definition));
        async Task Set(HttpClient client, string fieldId, object? value,
            HttpStatusCode expected = HttpStatusCode.NoContent)
        {
            using var response = await client.PutAsJsonAsync(path + "/backfills", new { typeId = "issue", fieldId, value });
            Assert.Equal(expected, response.StatusCode);
        }

        await Set(owner, "title", "overwrite", HttpStatusCode.UnprocessableEntity);
        await Set(owner, "assignee", " ", HttpStatusCode.UnprocessableEntity);
        await Set(owner, "verified", "false", HttpStatusCode.UnprocessableEntity);
        await Set(owner, "verified", false);
        await Set(owner, "assignee", "maya");
        var blocked = await BlockedProblem(owner, path);
        Assert.Contains(Diagnostics(blocked), d => String(d, "code") == "unique_conflict" &&
            d.GetProperty("blockingFields").EnumerateArray().Any(f => f.GetString() == "assignee"));
        Assert.Equal(1, Revision(await owner.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, missing))));

        await Set(owner, "assignee", null);
        Assert.Contains(Diagnostics(await owner.GetFromJsonAsync<JsonElement>(path)), d => String(d, "code") == "required_field");
        await Set(owner, "assignee", "triage");
        await Write(owner, HttpMethod.Post, path + "/apply", new { }, HttpStatusCode.OK);
        var record = await owner.GetFromJsonAsync<JsonElement>(DocumentUrl(workspace, missing));
        Assert.False(record.GetProperty("fields").GetProperty("verified").GetBoolean());
        Assert.Equal(2, Revision(record));
        await Error(await owner.PostAsJsonAsync(DocumentsUrl(workspace), new { typeId = "issue",
            fields = new { title = "Collision", assignee = "triage", verified = false } }), HttpStatusCode.Conflict, "unique_conflict");
    }
}
