using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenKern.Client.Components.WorkspacesAndDefinitions.DefinitionProposals.Components;
using OpenKern.Client.Components.WorkspacesAndDefinitions.DefinitionProposals.DataAccess;
using Xunit;

namespace OpenKern.Tests;

public sealed class ConfigurationStudioTests
{
    [Theory]
    [InlineData("In Progress", "inProgress")]
    [InlineData("Über 𐐀", "über𐐀")]
    [InlineData("⚑", "")]
    public void SuggestIdentifiersFromUnicodeWords(string label, string id)
    {
        Assert.Equal(id, ElementIdentity.Suggest(label));
    }

    [Fact]
    public void AppendingAStateKeepsTheExistingOrderAcrossDraftAndProposalReloads()
    {
        var stored = JsonSerializer.Deserialize<JsonElement>("""
                                                             {"documentTypes":{"issue":{"workflow":{"initialState":"todo",
                                                               "states":{"done":"Done","todo":"To Do","inReview":"In Review","inProgress":"In Progress"},
                                                               "transitions":{"start":{"from":"todo"},"review":{"from":"inProgress"},"resume":{"from":"inReview"}}}}}}
                                                             """);
        var live = SetupJson.ReadStudioDefinition(stored);
        var draft = live.DeepClone();
        var flow = draft["documentTypes"]!["issue"]!["workflow"]!;
        flow["states"]!["blocked"] = "Blocked";
        string[] expected = ["todo", "inProgress", "inReview", "done", "blocked"];
        Assert.Equal(expected, SetupJson.StateOrder(flow));
        Assert.Equal(expected, SetupJson.StateOrder(JsonNode.Parse(flow.ToJsonString())));
        var proposal = SetupJson.ReadStudioDefinition(JsonSerializer.SerializeToElement(draft), live);
        Assert.Equal(expected, SetupJson.StateOrder(proposal["documentTypes"]!["issue"]!["workflow"]));
        Assert.Null(flow["stateOrder"]);
    }

    [Fact]
    public void SchemaAndPickerHaveExactlyTheSameCanonicalNames()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "schemas", "workspace-definition.schema.json");
        var schema = JsonNode.Parse(File.ReadAllText(path))!;
        var icons = schema["$defs"]!["elementAppearance"]!["properties"]!["icon"]!["enum"]!.AsArray();
        Assert.Equal(icons.Select(icon => icon!.ToString()).Order(), StudioIcons.All.Order());
        Assert.Equal("triangle-alert", StudioIcons.Search(" ALERT_triangle ").First());
        Assert.Empty(StudioIcons.Search("no-such-icon-available"));
    }

    [Fact]
    public void ResettingAppearancePrunesOnlyEmptyAncestors()
    {
        var definition = JsonNode.Parse("""{"appearance":{"workspace":{"icon":"flag"}}}""")!.AsObject();
        var state = new StudioAppearance { Icon = "triangle-alert", Color = "#ad503b" };
        state.Write(definition, "states", "issue", "blocked");
        state.Color = "";
        state.Write(definition, "states", "issue", "blocked");
        Assert.Equal("""{"icon":"triangle-alert"}""",
            definition["appearance"]!["states"]!["issue"]!["blocked"]!.ToJsonString());
        state.Icon = "";
        state.Write(definition, "states", "issue", "blocked");
        Assert.Equal("""{"workspace":{"icon":"flag"}}""", definition["appearance"]!.ToJsonString());
    }
}

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task PublishedTransitionGrantLetsTheAssignedEditorMoveAnExistingIssue()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var workspace = await Activate(host, definition);
        using var owner = host.As("owner", "issue-admins");
        using var maya = host.As("maya", "issue-editors");
        using var lukas = host.As("lukas", "issue-editors");
        var issue = await CreateDocument(maya, workspace, "issue", new { title = "Review invoice", assignee = "maya" });
        var url = DocumentUrl(workspace, issue);
        var flow = definition["documentTypes"]!["issue"]!["workflow"]!;
        flow["states"]!["blocked"] = "Blocked";
        flow["transitions"]!["block"] = JsonNode.Parse("""{"label":"Block","from":"inProgress","to":"blocked"}""");
        var grant = definition["roles"]!["editor"]!["documents"]!["issue"]!.AsObject();
        Assert.Equal("", SetupJson.TransitionChoice(grant, "block"));
        SetupJson.SetTransitionChoice(grant, "block", "when:assigned");
        var proposal = await StageMigration(owner, workspace, definition);
        await Write(owner, HttpMethod.Post, ProposalPath(workspace, proposal) + "/apply", new { }, HttpStatusCode.OK);

        async Task<bool> CanBlock(HttpClient caller) => (await caller.GetFromJsonAsync<JsonElement>(url))
            .GetProperty("capabilities").GetProperty("transitions").TryGetProperty("block", out _);
        Assert.False(await CanBlock(maya));
        await Transition(maya, url, "start", 1);
        Assert.True(await CanBlock(maya));
        Assert.False(await CanBlock(lukas));
        await Transition(maya, url, "block", 2);
        var moved = await maya.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal("blocked", moved.GetProperty("state").GetString());
        Assert.False(await CanBlock(maya));
    }

    [Fact]
    public async Task CorrectedMappingsNeedConfirmationEvenAfterReopeningTheProposal()
    {
        await using var host = fixture.OpenHost(false);
        var original = Example("issue-tracker");
        var workspace = await Activate(host, original);
        using var owner = host.As("owner", "issue-admins");
        var candidate = RenameReview(original);
        var id = await StageMigration(owner, workspace, candidate);
        var path = ProposalPath(workspace, id);
        using var browser = host.As("owner", "issue-admins");
        browser.BaseAddress = new Uri(browser.BaseAddress!, "api/");
        var api = new InitialProposalClient(browser);
        var mappings = new
            { mappings = new[] { new { typeId = "issue", from = "inReview", to = "awaitingApproval" } } };
        using var saved = await owner.PutReviewedAsync(path + "/mappings", mappings);
        saved.EnsureSuccessStatusCode();
        candidate["label"] = "Corrected tracker";
        var savedPreview = await api.PreviewAsync(workspace, id, default);
        await api.ReplaceAsync(workspace, id, candidate.AsObject(), savedPreview.Revision, default);
        var preview = await api.PreviewAsync(workspace, id, default);
        Assert.False(preview.Ready);
        Assert.Empty(preview.Mappings);
        var previous = Assert.Single(preview.PreviousMappings);
        await Error(await owner.ApplyReviewedAsync(path), HttpStatusCode.Conflict);
        await Error(await owner.ApplyReviewedAsync(path, mappings), HttpStatusCode.Conflict, "mappings_not_reviewed");
        await Error(await owner.ApplyReviewedAsync(path, new { mappings = Array.Empty<object>() }),
            HttpStatusCode.Conflict, "mappings_not_reviewed");
        await api.MappingsAsync(workspace, preview, [previous], default);
        var stale = await Assert.ThrowsAsync<HttpRequestException>(() => api.ApplyAsync(workspace, preview, default));
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        var confirmed = await api.PreviewAsync(workspace, id, default);
        Assert.True(confirmed.Ready);
        Assert.Empty(confirmed.PreviousMappings);
        Assert.Equal(previous, Assert.Single(confirmed.Mappings));
        await api.ApplyAsync(workspace, confirmed, default);
    }

    [Fact]
    public async Task StudioIconSurvivesActivationViewPresentationAndExport()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var workspace = await Activate(host, definition);
        using var owner = host.As("owner", "issue-admins", "issue-editors");
        definition["appearance"]!["states"] = JsonNode.Parse("""{"issue":{"todo":{"icon":"triangle-alert"}}}""");
        var proposal = await StageMigration(owner, workspace, definition);
        await Write(owner, HttpMethod.Post, ProposalPath(workspace, proposal) + "/apply", new { }, HttpStatusCode.OK);
        var page = await owner.GetFromJsonAsync<JsonElement>(ViewUrl(workspace, "openIssues"));
        var lane = page.GetProperty("presentation").GetProperty("lanes").EnumerateArray()
            .Single(l => l.GetProperty("stateId").GetString() == "todo");
        Assert.Equal("triangle-alert", lane.GetProperty("appearance").GetProperty("icon").GetString());
        var exported = await owner.GetFromJsonAsync<JsonObject>($"/api/workspaces/{workspace}/definition/export");
        Assert.True(JsonNode.DeepEquals(definition, exported));
        definition["appearance"]!["states"]!["issue"]!["todo"]!["icon"] = "missing-icon";
        var denied = await owner.PostAsJsonAsync(ProposalCollection(workspace) + "?baseVersion=2", definition);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, denied.StatusCode);
        Assert.Contains("/appearance/states/issue/todo/icon", await denied.Content.ReadAsStringAsync());
    }
}
