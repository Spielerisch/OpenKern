using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using BlazorBlueprint.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenKern.Client.Components.QueriesAndExport.Views.Components;
using OpenKern.Client.Components.WorkflowAndDelivery.TransitionAttempts.DataAccess;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.QueriesAndExport.Views.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task BothBoardLayoutsRenderTheAssigneeQueryAndItsAuthorizedCards()
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        await using var host = fixture.OpenHost(false);
        var workspace = await Activate(host, Example("issue-tracker"));
        using var editor = host.As("editor", "issue-editors");
        using var lukas = host.As("lukas", "issue-assignees");
        await CreateDocument(editor, workspace, "issue", new { title = "My receipt", assignee = "lukas" });
        await CreateDocument(editor, workspace, "issue", new { title = "Other receipt", assignee = "maya" });
        var result = (await lukas.GetFromJsonAsync<ViewPage>(ViewUrl(workspace, "myOpenIssues")))!;

        var services = new ServiceCollection().AddLogging();
        services.AddBlazorBlueprintComponents();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        foreach (var table in new[] { false, true })
        {
            var html = await renderer.Dispatcher.InvokeAsync(async () =>
            {
                var component = await renderer.RenderComponentAsync<SavedViewBoard>(ParameterView.FromDictionary(
                    new Dictionary<string, object?>
                    {
                        [nameof(SavedViewBoard.Result)] = result,
                        [nameof(SavedViewBoard.Presentation)] = result.Presentation,
                        [nameof(SavedViewBoard.IsTable)] = table,
                        [nameof(SavedViewBoard.BoardUrl)] = "?view=myOpenIssues",
                        [nameof(SavedViewBoard.TableUrl)] = "?view=myOpenIssues&layout=table"
                    }));
                return WebUtility.HtmlDecode(component.ToHtmlString());
            });
            Assert.Contains("Assignee subject = me", html);
            Assert.Contains("State ≠ Done", html);
            Assert.Contains("My receipt", html);
            Assert.DoesNotContain("Other receipt", html);
            Assert.DoesNotContain("class=\"card-move\"", html);
            Assert.DoesNotContain("draggable=\"true\"", html);
            Assert.Contains(table ? "<table" : "No matching issues", html);
            if (table)
            {
                Assert.Matches(
                    @"<a class=""record-identity""[^>]*>\s*<span class=""record-number"">ISS-\d+</span>\s*<span>My receipt</span>\s*</a>",
                    html);
                Assert.Matches(@"<span class=""state-chip""[^>]*><span aria-hidden=""true"">[^<]+</span>To Do</span>",
                    html);
            }
        }
    }

    [Fact]
    public async Task BoardMoveOffersOnlyTheCallersTransitionsToTheChosenLane()
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var actions = definition["documentTypes"]!["issue"]!["workflow"]!["transitions"]!;
        actions["duplicate"] = actions["close"]!.DeepClone();
        actions["duplicate"]!["label"] = "Close as duplicate";
        definition["roles"]!["editor"]!["documents"]!["issue"]!["transitions"]!.AsArray().Add("duplicate");
        var workspace = await Activate(host, definition);
        using var editor = host.As("maya", "issue-editors");
        using var closer = host.As("lukas", "issue-closers");
        var id = await CreateDocument(editor, workspace, "issue", new { title = "Review invoice" });
        var url = DocumentUrl(workspace, id);
        await Transition(editor, url, "start", 1);

        async Task<string> MoveForm(HttpClient caller, string destination)
        {
            var document = (await caller.GetFromJsonAsync<DocumentView>(url))!;
            var page = (await caller.GetFromJsonAsync<ViewPage>(ViewUrl(workspace, "openIssues")))!;
            var services = new ServiceCollection().AddLogging();
            services.AddBlazorBlueprintComponents();
            services.AddSingleton(new TransitionRequests(caller));
            await using var provider = services.BuildServiceProvider();
            await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
            return await renderer.Dispatcher.InvokeAsync(async () =>
                (await renderer.RenderComponentAsync<BoardMoveForm>(
                    ParameterView.FromDictionary(new Dictionary<string, object?>
                    {
                        [nameof(BoardMoveForm.WorkspaceId)] = workspace, [nameof(BoardMoveForm.Document)] = document,
                        [nameof(BoardMoveForm.Presentation)] = page.Presentation,
                        [nameof(BoardMoveForm.InitialDestination)] = destination
                    }))).ToHtmlString());
        }

        var choices = await MoveForm(editor, "done");
        Assert.Contains("Choose a transition.", choices);
        Assert.Contains(">Close<", choices);
        Assert.Contains("Close as duplicate", choices);
        Assert.DoesNotContain("Request review", choices);
        var direct = await MoveForm(closer, "done");
        Assert.Contains("Read only", direct);
        Assert.Contains("Request Close", direct);
        Assert.DoesNotContain("Close as duplicate", direct);
        var unavailable = await MoveForm(closer, "inReview");
        Assert.Contains("That move is no longer available.", unavailable);
        Assert.DoesNotContain("Request review", unavailable);
    }
}