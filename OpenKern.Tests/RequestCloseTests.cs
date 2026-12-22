using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlazorBlueprint.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenKern.Client.Components.WorkflowAndDelivery.TransitionAttempts.Components;
using OpenKern.Client.Components.WorkflowAndDelivery.TransitionAttempts.DataAccess;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.QueriesAndExport.Views.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RequestCloseTracksTheSameCheckedAttemptAcrossARetry(bool accepted)
    {
        await using var receiver = await WorkflowReceiver.Start();
        await using var host = fixture.OpenHost();
        var workspace = await Activate(host, Example("issue-tracker"), receiver);
        using var editor = host.As("lukas", "issue-editors");
        var id = await CreateDocument(editor, workspace, "issue",
            new { title = "Correct invoice totals", assignee = "reader" });
        var url = DocumentUrl(workspace, id);
        await Transition(editor, url, "start", 1);

        using var client = host.As("lukas", "issue-editors");
        client.BaseAddress = new Uri(client.BaseAddress!, "api/");
        var requests = new TransitionRequests(client);
        var command = new RunTransition(JsonSerializer.SerializeToElement(new { resolution = "Corrected the total." }),
            2);
        var key = Guid.NewGuid();
        var receipt = await requests.SubmitAsync(workspace, id, "close", command, key, default);
        var attempt = receipt.AttemptId!.Value;
        Assert.Equal(receipt, await requests.SubmitAsync(workspace, id, "close", command, key, default));
        Assert.Equal("pending", (await requests.OutcomeAsync(workspace, id, attempt, default))!.Status);
        var boardUrl = ViewUrl(workspace, "openIssues");
        var pendingBoard = (await editor.GetFromJsonAsync<ViewPage>(boardUrl))!;
        var pendingCard = Assert.Single(pendingBoard.Items);
        Assert.Equal("inProgress", pendingCard.State);
        Assert.True(pendingCard.Capabilities!.Pending);
        Assert.Empty(pendingCard.Capabilities.Transitions);
        Assert.Equal(1, pendingBoard.Presentation!.Lanes.Single(l => l.StateId == "inProgress").Count);
        using var reader = host.As("reader", "issue-assignees");
        reader.BaseAddress = new Uri(reader.BaseAddress!, "api/");
        Assert.Null(await new TransitionRequests(reader).OutcomeAsync(workspace, id, attempt, default));

        var check = await receiver.NextCheck();
        check.Response.SetResult(new WorkflowReceiver.Reply(200, accepted,
            accepted ? null : "Finance approval is missing."));
        var status = accepted ? "accepted" : "declined";
        await WaitForAttempt(editor, $"{url}/attempts/{attempt}", status);
        var outcome = await requests.OutcomeAsync(workspace, id, attempt, default);
        Assert.Equal(status, outcome!.Status);
        var settledBoard = (await editor.GetFromJsonAsync<ViewPage>(boardUrl))!;
        Assert.Equal(accepted ? 0 : 1, settledBoard.Total);
        Assert.Equal(settledBoard.Total, settledBoard.Presentation!.Lanes.Single(l => l.StateId == "inProgress").Count);
        if (!accepted) Assert.Contains("close", Assert.Single(settledBoard.Items).Capabilities!.Transitions.Keys);
        Assert.Equal("lukas", outcome.SubmittedBy);
        Assert.Equal(WorkspaceApiHost.Issuer, outcome.SubmittedByIssuer);
        var current = (await editor.GetFromJsonAsync<DocumentView>(url))!;
        Assert.Equal(accepted ? "done" : "inProgress", current.State);
        Assert.Equal(accepted, current.Fields.TryGetProperty("resolution", out var resolution));
        if (accepted)
        {
            Assert.Equal("Corrected the total.", resolution.GetString());
            var revision = await editor.GetFromJsonAsync<DocumentRevision>($"{url}/revisions/{current.Revision}");
            Assert.Equal(outcome.SubmittedBy, revision!.ActorSubject);
            Assert.Equal(outcome.SubmittedByIssuer, revision.ActorIssuer);
        }
        else
        {
            Assert.Equal("Finance approval is missing.", outcome.Reason);
        }
    }

    [Fact]
    public async Task ReadOnlyResolutionBlocksCloseUntilAnEditorSuppliesTheValue()
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        await using var host = fixture.OpenHost(false);
        var workspace = await Activate(host, Example("issue-tracker"));
        using var editor = host.As("editor", "issue-editors");
        using var closer = host.As("lukas", "issue-closers");
        var id = await CreateDocument(editor, workspace, "issue", new { title = "Confirm refund" });
        var url = DocumentUrl(workspace, id);
        await Transition(editor, url, "start", 1);

        var services = new ServiceCollection().AddLogging();
        services.AddBlazorBlueprintComponents();
        services.AddSingleton(new TransitionRequests(closer));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());

        async Task<string> Render(HttpClient client, HtmlRenderer htmlRenderer)
        {
            var document = (await client.GetFromJsonAsync<DocumentView>(url))!;
            return await htmlRenderer.Dispatcher.InvokeAsync(async () =>
            {
                var form = await htmlRenderer.RenderComponentAsync<TransitionForm>(ParameterView.FromDictionary(
                    new Dictionary<string, object?>
                    {
                        [nameof(TransitionForm.WorkspaceId)] = workspace, [nameof(TransitionForm.Document)] = document,
                        [nameof(TransitionForm.TransitionId)] = "close",
                        [nameof(TransitionForm.Action)] = document.Capabilities!.Transitions["close"]
                    }));
                return WebUtility.HtmlDecode(form.ToHtmlString());
            });
        }

        var blank = await Render(closer, renderer);
        Assert.Contains("Read only", blank);
        Assert.Contains("Ask an editor to fill in Resolution", blank);
        Assert.Contains("disabled", blank);
        Assert.DoesNotContain("<textarea", blank);
        await Write(editor, HttpMethod.Patch, url,
            new { expectedRevision = 2, fields = new { resolution = "Approved." } }, HttpStatusCode.OK);
        var ready = await Render(closer, renderer);
        Assert.Contains("Approved.", ready);
        Assert.DoesNotContain("Ask an editor", ready);
        Assert.DoesNotContain(" disabled", ready);
    }
}