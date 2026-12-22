using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using BlazorBlueprint.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.HtmlRendering.Infrastructure;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenKern.Client.Components.WorkflowAndDelivery.TransitionAttempts.Components;
using OpenKern.Client.Components.WorkflowAndDelivery.TransitionAttempts.DataAccess;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task CheckedTransitionRejectsInexactQuantitiesBeforeCreatingAnAttempt()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var issue = definition["documentTypes"]!["issue"]!;
        issue["fields"]!["effort"] = JsonNode.Parse("""{"type":"quantity","label":"Effort"}""");
        issue["workflow"]!["transitions"]!["close"]!["requiredFields"]!.AsArray().Add("effort");
        var workspace = await Activate(host, definition);
        using var editor = host.As("editor", "issue-editors");
        var url = DocumentUrl(workspace, await CreateIssue(editor, workspace, "Check effort"));
        await Transition(editor, url, "start", 1);
        var key = Guid.NewGuid();

        Task<HttpResponseMessage> Close(string token) =>
            Send(editor, HttpMethod.Post, url + "/transitions?transition=close",
                new { expectedRevision = 2, fields = new { resolution = "Done", effort = JsonElement.Parse(token) } }, key);

        foreach (var token in new[] { "1e-29", "12345678901234567890123456789.5" })
            await Error(await Close(token), HttpStatusCode.UnprocessableEntity, "invalid_field");
        Assert.Equal(2, Revision(await editor.GetFromJsonAsync<JsonElement>(url)));
        Assert.Equal(2, (await editor.GetFromJsonAsync<JsonElement>(url + "/history")).GetArrayLength());
        Assert.Empty((await editor.GetFromJsonAsync<JsonElement>(url + "/attempts")).EnumerateArray());

        using var accepted = await Close("1e-28");
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        Assert.Single((await editor.GetFromJsonAsync<JsonElement>(url + "/attempts")).EnumerateArray());
    }
}

public sealed class TransitionQuantityTests
{
    [Theory]
    [InlineData("1e-29", false, "0")]
    [InlineData("12345678901234567890123456789.5", true, "12.50")]
    [InlineData("1e-", false, "1e-28")]
    [InlineData("", true, "0")]
    [InlineData("-", false, "")]
    public async Task TransitionBlocksInvalidQuantityThenRetriesTheExactCorrection(
        string invalid, bool required, string correction)
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        var workspace = Guid.NewGuid();
        var action = new TransitionCapability(required ? ["count"] : [])
        {
            Label = "Approve", TargetLabel = "Approved", TargetState = "approved",
            RequiresCheck = true, InputFields = ["count"]
        };
        var document = new DocumentView(Guid.NewGuid(), "stocktake", null, "draft", 7,
            JsonSerializer.SerializeToElement(new { count = 8 }))
        {
            FieldSchema = [new ReadableField("count", "Count", "quantity", false, null)],
            Capabilities = new DocumentCapabilities(false, ["count"],
                new Dictionary<string, TransitionCapability> { ["approve"] = action })
        };
        var spy = new SubmissionSpy(document.DocumentId);
        using var api = new HttpClient(spy);
        api.BaseAddress = new Uri("https://example.test/api/");
        var services = new ServiceCollection().AddLogging();
        services.AddBlazorBlueprintComponents();
        services.AddSingleton(new TransitionRequests(api));
        await using var provider = services.BuildServiceProvider();
        await using var form = new FormRenderer(provider);
        await form.Dispatcher.InvokeAsync(async () =>
        {
            await form.RenderAsync(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(TransitionForm.WorkspaceId)] = workspace, [nameof(TransitionForm.Document)] = document,
                [nameof(TransitionForm.TransitionId)] = "approve", [nameof(TransitionForm.Action)] = action
            }));
            await form.DispatchAsync("oninput", new ChangeEventArgs { Value = invalid });
            await form.DispatchAsync("onsubmit", EventArgs.Empty);
            Assert.Empty(spy.Requests);
            var html = form.Html();
            // A native number input reports an empty value for an unfinished exponent.
            Assert.Contains("type=\"text\"", html);
            Assert.Contains("inputmode=\"decimal\"", html);
            Assert.Contains("role=\"status\"", html);
            Assert.Contains(invalid == "" ? "Enter Count to continue." : "Enter a valid value for Count.", html);
            Assert.Contains($"value=\"{invalid}\"", html);

            await form.DispatchAsync("oninput", new ChangeEventArgs { Value = correction });
            await form.DispatchAsync("onsubmit", EventArgs.Empty);
            var request = Assert.Single(spy.Requests);
            Assert.NotEqual(Guid.Empty, request.Key);
            Assert.Equal($"/api/workspaces/{workspace}/documents/{document.DocumentId}/transitions?transition=approve",
                request.Path);
            using var body = JsonDocument.Parse(request.Body);
            Assert.Equal(document.Revision, body.RootElement.GetProperty("expectedRevision").GetInt64());
            var count = body.RootElement.GetProperty("fields").GetProperty("count");
            Assert.True(JsonElement.DeepEquals(JsonElement.Parse(correction == "" ? "null" : correction), count));

            Assert.Contains("Retry request", form.Html());
            await form.DispatchAsync("onsubmit", EventArgs.Empty);
            Assert.Equal(2, spy.Requests.Count);
            Assert.Equal(request, spy.Requests[1]);
        });
    }

    private sealed class SubmissionSpy(Guid document) : HttpMessageHandler
    {
        public List<(Guid Key, string Path, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Requests.Add((Guid.Parse(request.Headers.GetValues("Idempotency-Key").Single()),
                request.RequestUri!.PathAndQuery, await request.Content!.ReadAsStringAsync(ct)));
            if (Requests.Count == 1) throw new HttpRequestException("Lost response");
            return new HttpResponseMessage(HttpStatusCode.Accepted)
            {
                Content = JsonContent.Create(new DocumentWriteResult(202, document, 7, Guid.NewGuid()))
            };
        }
    }

    // Dispatch the actual Razor event bindings, including submit when the button is disabled.
#pragma warning disable BL0006
    private sealed class FormRenderer(IServiceProvider services)
        : StaticHtmlRenderer(services, services.GetRequiredService<ILoggerFactory>())
    {
        private int _id;

        public Task RenderAsync(ParameterView parameters)
        {
            _id = AssignRootComponentId(InstantiateComponent(typeof(TransitionForm)));
            return RenderRootComponentAsync(_id, parameters);
        }

        public Task DispatchAsync(string name, EventArgs args)
        {
            var frames = GetCurrentRenderTreeFrames(_id);
            var handler = frames.Array.Take(frames.Count).Single(frame =>
                frame.FrameType == RenderTreeFrameType.Attribute && frame.AttributeName == name);
            return DispatchEventAsync(handler.AttributeEventHandlerId, null, args);
        }

        public string Html()
        {
            using var writer = new StringWriter();
            WriteComponentHtml(_id, writer);
            return WebUtility.HtmlDecode(writer.ToString());
        }
    }
#pragma warning restore BL0006
}
