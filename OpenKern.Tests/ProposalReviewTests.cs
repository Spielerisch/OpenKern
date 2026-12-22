using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using BlazorBlueprint.Components;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenKern.Client.Components.QueriesAndExport.Views.DataAccess;
using OpenKern.Client.Components.QueriesAndExport.Views.Pages;
using OpenKern.Client.Components.WorkspacesAndDefinitions.DefinitionProposals.DataAccess;
using OpenKern.Client.Components.WorkspacesAndDefinitions.DefinitionProposals.Pages;
using OpenKern.Client.Layout;
using OpenKern.Components.QueriesAndExport.Views.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Theory]
    [InlineData("manageRoles")]
    [InlineData("assignRoles")]
    public async Task RemovingAnUnassignedRoleRequiresManagementAndAssignmentRights(string grant)
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        definition["roles"]!["unassigned"] = JsonNode.Parse("""{"workspaceActions":["readDefinition"]}""");
        definition["roles"]!["limited"] = new JsonObject
        {
            ["workspaceActions"] = new JsonArray("readDefinition", "editDefinition", "applyMigration", grant)
        };
        var workspace = await Activate(host, definition);
        using var owner = host.As("owner", "issue-admins");
        using var limited = host.As("limited");
        await GrantRole(owner, $"/api/workspaces/{workspace}/role-assignments", Binding("limited", "limited"));
        var id = await StageMigration(owner, workspace, definition);
        var proposal = ProposalPath(workspace, id);
        definition["roles"]!.AsObject().Remove("unassigned");
        await Error(await limited.PostAsJsonAsync(ProposalCollection(workspace), definition), HttpStatusCode.Forbidden);
        await Error(await limited.PutAsJsonAsync(proposal, definition), HttpStatusCode.Forbidden);
        (await owner.PutAsJsonAsync(proposal, definition)).EnsureSuccessStatusCode();
        var preview = await limited.GetFromJsonAsync<JsonElement>(proposal);
        Assert.False(preview.GetProperty("canApply").GetBoolean());
        await Error(await limited.PostAsJsonAsync(proposal + "/apply", new { }), HttpStatusCode.Forbidden);
        await Write(owner, HttpMethod.Post, proposal + "/apply", new { }, HttpStatusCode.OK);
    }

    [Fact]
    public async Task ConfigurationReviewShowsRetirementAndOnlyAuthorizedAssignments()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        definition["roles"]!["contractor"] = JsonNode.Parse("""{"workspaceActions":["readDefinition"]}""");
        definition["roles"]!["manager"] = JsonNode.Parse("""
            {"workspaceActions":["readDefinition","manageRoles","applyMigration"]}
            """);
        definition["roles"]!["assigner"] = JsonNode.Parse("""{"workspaceActions":["assignRoles"]}""");
        var workspace = await Activate(host, definition);
        using var owner = host.As("owner", "issue-admins");
        var assignments = $"/api/workspaces/{workspace}/role-assignments";
        await GrantRole(owner, assignments, Binding("manager", "manager"));
        await GrantRole(owner, assignments, Binding("operator", "manager"));
        await GrantRole(owner, assignments, Binding("operator", "assigner"));

        var issue = definition["documentTypes"]!["issue"]!;
        issue["fields"]!.AsObject().Remove("resolution");
        issue["workflow"]!["transitions"]!["close"]!.AsObject().Remove("requiredFields");
        definition["roles"]!.AsObject().Remove("contractor");
        definition["views"]!["myOpenIssues"]!["label"] = "New name";
        var id = await StageMigration(owner, workspace, definition);
        var path = ProposalPath(workspace, id);

        using var manager = host.As("manager");
        var before = await manager.GetFromJsonAsync<JsonElement>(path);
        await GrantRole(owner, assignments, Binding("private-user", "contractor"));
        var after = await manager.GetFromJsonAsync<JsonElement>(path);
        Assert.True(JsonElement.DeepEquals(before, after), "The preview exposed the existence of a hidden assignment.");
        Assert.Empty(after.GetProperty("affectedAssignments").EnumerateArray());

        async Task<string> Review(string subject, string culture)
        {
            using var api = host.As(subject);
            api.BaseAddress = new Uri(api.BaseAddress!, "api/");
            return await ProposalReviewTests.Render(api, InitialProposalClient.Path(workspace, id) + "/setup?section=review",
                culture, tree =>
                {
                    tree.OpenComponent<WorkspaceSetup>(0);
                    tree.AddComponentParameter(1, nameof(WorkspaceSetup.WorkspaceId), workspace);
                    tree.AddComponentParameter(2, nameof(WorkspaceSetup.ProposalId), id);
                    tree.CloseComponent();
                });
        }

        var restricted = await Review("manager", "en");
        Assert.Contains("Retiring fields", restricted);
        Assert.Contains("issue / resolution", restricted);
        Assert.Contains("Archived values and revision history keep their read restrictions", restricted);
        Assert.DoesNotContain("private-user", restricted);
        Assert.DoesNotContain("Role assignments to revoke", restricted);
        Assert.DoesNotContain("Activate version", restricted);
        var authorized = await Review("operator", "de");
        Assert.Contains("Stillzulegende Felder", authorized);
        Assert.Contains("Zu entziehende Rollenzuweisungen", authorized);
        Assert.Contains("private-user", authorized);
        Assert.Contains(WorkspaceApiHost.Issuer, authorized);
        Assert.Contains("contractor", authorized);
    }
}

public sealed class ProposalReviewTests
{
    private static readonly Guid Workspace = Guid.NewGuid();
    private static readonly Guid Proposal = Guid.NewGuid();
    private static readonly string ReviewPath = InitialProposalClient.Path(Workspace, Proposal) + "/setup?section=review";
    private static readonly ActiveDefinition Active = new(3, Definition("My work"));
    private static readonly ProposalPreview Preview = new(Proposal, 3, Definition("Our work"), true, [])
    {
        ActiveVersion = 3, HasAdminMapping = true, CanApply = true, Revision = "reviewed"
    };

    private static JsonElement Definition(string view, string workspace = "Support")
    {
        var path = Path.Combine(AppContext.BaseDirectory, "examples", "issue-tracker.json");
        var definition = JsonNode.Parse(File.ReadAllText(path))!;
        definition["label"] = workspace;
        definition["views"]!["myOpenIssues"]!["label"] = view;
        return JsonSerializer.SerializeToElement(definition);
    }

    [Fact]
    public async Task TeamViewsDeepLinkRequiresFullReviewForMixedProposals()
    {
        var html = await TeamReview(Preview with { Definition = Definition("Our work", "Renamed workspace") });
        Assert.DoesNotContain("Publish changes", html);
        Assert.Contains(ReviewPath, html);
    }

    [Fact]
    public async Task TeamViewsDeepLinkCanPublishAViewLabelChange()
    {
        var html = await TeamReview(Preview);
        Assert.Contains("Publish changes", html);
        Assert.Contains("My work", html);
        Assert.Contains("Our work", html);
    }

    [Fact]
    public async Task TeamViewsAcceptsViewAppearanceAndTranslationsButRejectsUnrelatedSettings()
    {
        var draft = JsonNode.Parse(Active.Definition.GetRawText())!;
        draft["appearance"]!["navigation"] = JsonNode.Parse("""{"myOpenIssues":{"icon":"flag"}}""");
        draft["translations"]!["de"]!["views"] = JsonNode.Parse("""{"myOpenIssues":"Meine Aufgaben"}""");
        Task<string> RenderDraft() => TeamReview(Preview with { Definition = JsonSerializer.SerializeToElement(draft) });
        Assert.Contains("Publish changes", await RenderDraft());
        draft["appearance"]!["navigation"]!["unknown"] = JsonNode.Parse("""{"icon":"flag"}""");
        Assert.DoesNotContain("Publish changes", await RenderDraft());
        draft["appearance"]!["navigation"]!.AsObject().Remove("unknown");
        draft["translations"]!["de"]!["views"]!["unknown"] = "Unbekannt";
        Assert.DoesNotContain("Publish changes", await RenderDraft());
        draft["translations"]!["de"]!["views"]!.AsObject().Remove("unknown");
        draft["translations"]!["de"]!["label"] = "Aufgaben";
        Assert.DoesNotContain("Publish changes", await RenderDraft());
    }

    [Fact]
    public async Task TeamViewsRequiresFullReviewForMigrationsOrUncertainScope()
    {
        var mapping = new StateMapping("issue", "new", "done");
        ProposalPreview[] proposals =
        [
            Preview with { Mappings = [mapping] },
            Preview with { PreviousMappings = [mapping] },
            Preview with { Backfills = [new FieldBackfill("issue", "priority", JsonElement.Parse("1"))] },
            Preview with { RetiringFields = [new RetiringField("issue", "resolution")] },
            Preview with { AffectedAssignments = [new("issuer", "private-user", "manager")] },
            Preview with { BaseVersion = 2 },
            Preview with { ActiveVersion = 4 },
            Preview with { Revision = "" },
            Preview with { Definition = Active.Definition },
            Preview with { CanApply = false },
            Preview with { Ready = false }
        ];
        foreach (var proposal in proposals)
        {
            var html = await TeamReview(proposal);
            Assert.DoesNotContain("Publish changes", html);
            Assert.DoesNotContain("private-user", html);
            Assert.Contains(ReviewPath, html);
        }
    }

    private static async Task<string> TeamReview(ProposalPreview preview)
    {
        using var api = new HttpClient(new PreviewHandler(preview)) { BaseAddress = new Uri("https://example.test/api/") };
        return await Render(api, $"workspaces/{Workspace}/views/manage?proposal={Proposal}", "en", tree =>
        {
            tree.OpenComponent<TeamViews>(0);
            tree.AddComponentParameter(1, nameof(TeamViews.WorkspaceId), Workspace);
            tree.CloseComponent();
        });
    }

    internal static async Task<string> Render(HttpClient api, string path, string culture, RenderFragment content)
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddRazorComponents();
        builder.Services.AddBlazorBlueprintComponents();
        builder.Services.AddSingleton<NavigationManager>(new ReviewNavigation(path));
        builder.Services.AddSingleton<IWorkspaceDirectory>(new WorkspaceDirectory(api));
        builder.Services.AddSingleton(new InitialProposalClient(api));
        builder.Services.AddScoped<StudioDraftStorage>();
        await using var app = builder.Build();
        await using var scope = app.Services.CreateAsyncScope();
        await using var renderer = new HtmlRenderer(scope.ServiceProvider,
            scope.ServiceProvider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var root = await renderer.RenderComponentAsync<CascadingValue<WorkspaceLayout>>(
                ParameterView.FromDictionary(new Dictionary<string, object?>
                {
                    ["Value"] = new WorkspaceLayout(),
                    ["ChildContent"] = content
                }));
            return WebUtility.HtmlDecode(root.ToHtmlString());
        });
    }

    private sealed class ReviewNavigation : NavigationManager
    {
        public ReviewNavigation(string path) => Initialize("https://example.test/", "https://example.test/" + path);
    }

    private sealed class PreviewHandler(ProposalPreview preview) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            var path = request.RequestUri!.PathAndQuery;
            var content = path == $"/api/workspaces/{Workspace}/definition"
                ? JsonContent.Create(Active)
                : path == $"/api/workspaces/{Workspace}/proposals/{Proposal}"
                    ? JsonContent.Create(preview)
                    : throw new InvalidOperationException(path);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
