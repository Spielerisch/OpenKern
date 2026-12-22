using System.Globalization;
using OpenKern.Client.Components.WorkflowAndDelivery.TransitionAttempts.DataAccess;
using System.Net;
using System.Net.Http.Json;
using BlazorBlueprint.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenKern.Client.Components.DocumentsAndRelationships.Documents.Components;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.QueriesAndExport.Views.Contracts;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task DetailShowsOnlyCurrentActorsActionsAndSeparatesProposedFromCommittedValues()
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        await using var host = fixture.OpenHost(false);
        var workspace = await Activate(host, Example("issue-tracker"));
        using var editor = host.As("editor", "issue-editors");
        using var lukas = host.As("lukas", "issue-assignees");
        var id = await CreateDocument(editor, workspace, "issue", new { title = "Fix rounding", assignee = "lukas" });
        var url = DocumentUrl(workspace, id);
        await Transition(editor, url, "start", 1);

        var services = new ServiceCollection().AddLogging();
        services.AddBlazorBlueprintComponents();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());

        async Task<string> Facts(HtmlRenderer htmlRenderer, HttpClient actor)
        {
            var page = await actor.GetFromJsonAsync<ViewPage>(ViewUrl(workspace, "myOpenIssues"));
            var document = (await actor.GetFromJsonAsync<DocumentView>(url))!;
            var pending = document.Capabilities!.Pending
                ? await actor.GetFromJsonAsync<PendingMove>(url + "/attempts/current")
                : null;
            return await htmlRenderer.Dispatcher.InvokeAsync(async () =>
            {
                var facts = await htmlRenderer.RenderComponentAsync<IssueFacts>(ParameterView.FromDictionary(
                    new Dictionary<string, object?>
                    {
                        [nameof(IssueFacts.Document)] = document, [nameof(IssueFacts.Move)] = pending,
                        [nameof(IssueFacts.Presentation)] = page!.Presentation
                    }));
                return WebUtility.HtmlDecode(facts.ToHtmlString());
            });
        }

        var editorActions = await Facts(renderer, editor);
        Assert.Contains("aria-label=\"Close\"", editorActions);
        Assert.Contains("Destination state: Done", editorActions);
        var readonlyFacts = await Facts(renderer, lukas);
        Assert.DoesNotContain("Available actions", readonlyFacts);
        Assert.DoesNotContain("Resolution", readonlyFacts);
        var receipt = await Write(editor, HttpMethod.Post, url + "/transitions/close",
            new { expectedRevision = 2, fields = new { resolution = "Verified rounding adjustment" } },
            HttpStatusCode.Accepted);
        var readerFacts = await Facts(renderer, lukas);
        Assert.Contains("Check pending", readerFacts);
        Assert.DoesNotContain("Cancel request", readerFacts);
        Assert.Contains("In Progress → Done", readerFacts);
        Assert.DoesNotContain("Resolution", readerFacts);
        Assert.DoesNotContain("Verified rounding adjustment", readerFacts);
        Assert.DoesNotContain("Available actions", readerFacts);
        var editorFacts = await Facts(renderer, editor);
        Assert.Contains("Proposed Resolution", editorFacts);
        Assert.Contains("Cancel request", editorFacts);
        Assert.Contains("Verified rounding adjustment", editorFacts);
        Assert.DoesNotContain("Available actions", editorFacts);
        Assert.DoesNotContain("Verified rounding adjustment", editorFacts.Split("pending-panel")[0]);

        using var caller = host.As("editor", "issue-editors");
        caller.BaseAddress = new Uri(caller.BaseAddress!, "api/");
        var requests = new TransitionRequests(caller);
        var attempt = receipt.GetProperty("attemptId").GetGuid();
        await requests.CancelAsync(workspace, id, attempt, default);
        var settled = await Assert.ThrowsAsync<HttpRequestException>(() =>
            requests.CancelAsync(workspace, id, attempt, default));
        Assert.Equal(HttpStatusCode.Conflict, settled.StatusCode);
        var afterCancel = await Facts(renderer, editor);
        Assert.DoesNotContain("pending-panel", afterCancel);
        Assert.DoesNotContain("Verified rounding adjustment", afterCancel);
        Assert.Contains("aria-label=\"Close\"", afterCancel);
    }
}
