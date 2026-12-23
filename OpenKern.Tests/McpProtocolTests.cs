using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Xunit;

namespace OpenKern.Tests;

public sealed class McpProtocolTests
{
    private const string Credential = "synthetic-token.for-stdio-tests";
    private static readonly Uri Loopback = new("http://127.0.0.1:1");
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task NegotiatesToolsAndEnforcesEachSwitchOnTheServer(bool writes, bool proposals)
    {
        await using var client = await McpTestClient.StartAsync(Loopback, Credential, writes, proposals);
        Assert.Equal("OpenKern", client.ServerInfo?.Name);
        Assert.NotNull(client.ServerCapabilities?.Tools);
        Assert.Contains("untrusted", client.ServerInstructions);
        var tools = (await client.ListToolsAsync()).ToDictionary(t => t.Name, t => t.ProtocolTool);
        Assert.Equal(9 + (writes ? 3 : 0) + (proposals ? 1 : 0), tools.Count);
        foreach (var name in new[] { "list_workspaces", "describe_workspace", "describe_document_type",
                     "query_documents", "get_document", "get_document_history", "get_incoming", "get_definition",
                     "preview_definition_change" })
        {
            Assert.True(tools[name].Annotations!.ReadOnlyHint);
            Assert.Equal("object", tools[name].OutputSchema!.Value.GetProperty("type").GetString());
        }
        foreach (var name in new[] { "create_document", "update_document", "execute_transition", "propose_definition_change" })
        {
            if (name == "propose_definition_change" ? proposals : writes)
            {
                Assert.False(tools[name].Annotations!.ReadOnlyHint);
                Assert.Equal(name != "propose_definition_change", tools[name].Annotations!.IdempotentHint);
                continue;
            }
            Assert.False(tools.ContainsKey(name));
            await Assert.ThrowsAsync<McpProtocolException>(() => client.CallToolAsync(name).AsTask());
        }

        var schema = tools["query_documents"].InputSchema;
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
        var properties = schema.GetProperty("properties");
        Assert.Equal(50, properties.GetProperty("limit").GetProperty("maximum").GetInt32());
        var condition = properties.GetProperty("filter").GetProperty("properties")
            .GetProperty("conditions").GetProperty("items");
        Assert.Equal("operator", Assert.Single(condition.GetProperty("required").EnumerateArray()).GetString());
        if (writes)
        {
            var required = tools["update_document"].InputSchema.GetProperty("required").EnumerateArray()
                .Select(p => p.GetString()).ToArray();
            Assert.Contains("expectedRevision", required);
            Assert.Contains("requestId", required);
        }
    }

    [Fact]
    public async Task RejectsMalformedInputsAndAttemptsToSupplyCredentialsOrRoutesBeforeSending()
    {
        await using var client = await McpTestClient.StartAsync(Loopback, Credential, writes: true);
        var workspaceId = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        async Task Invalid(string name, object input, string code = "invalid_arguments")
        {
            var args = JsonSerializer.SerializeToElement(input).EnumerateObject()
                .ToDictionary(p => p.Name, p => (object?)p.Value);
            AssertError(await client.CallToolAsync(name, args), code);
        }
        await Invalid("list_workspaces", new { accessToken = "other", subject = "owner" });
        await Invalid("describe_workspace", new { workspaceId, baseUrl = "http://example.org" });
        await Invalid("get_document", new { workspaceId, documentId = "../../definition" });
        await Invalid("get_document", new { workspaceId = Guid.Empty, documentId });
        await Invalid("query_documents", new { workspaceId, typeId = "t", viewId = "v" });
        await Invalid("query_documents", new { workspaceId, typeId = "t", limit = "5" });
        await Invalid("query_documents", new { workspaceId, typeId = "t", offset = -1 });
        await Invalid("query_documents", new { workspaceId, typeId = "t", text = new string('x', 270000) }, "input_too_large");
        await Invalid("get_incoming", new { workspaceId, documentId, field = "owner" });
        await Invalid("get_document_history", new { workspaceId, documentId, limit = 21 });
        await Invalid("update_document", new { workspaceId, documentId, requestId, fields = new { } });
        await Invalid("update_document", new { workspaceId, documentId, requestId, fields = new { }, expectedRevision = 0 });
        await Invalid("create_document", new { workspaceId, typeId = "t", requestId, fields = new[] { "field" } });
        await Invalid("execute_transition", new { workspaceId, documentId, transition = "start", expectedRevision = 1 });
        await Invalid("preview_definition_change", new { workspaceId, baseVersion = 1, definition = (object?)null });
    }

    [Theory]
    [InlineData("BaseUrl", "http://not-loopback.example.org")]
    [InlineData("BaseUrl", "https://user:password@example.org")]
    [InlineData("AccessToken", "")]
    [InlineData("AccessToken", "bad token")]
    [InlineData("TimeoutSeconds", "0")]
    [InlineData("AllowDocumentWrites", "yes")]
    [InlineData("AllowProposals", "1")]
    public async Task ConfigurationFailsClosedWithoutEchoingSettings(string key, string value)
    {
        var info = StartInfo();
        info.Environment["OpenKern__" + key] = value;
        using var process = Process.Start(info)!;
        process.StandardInput.Close();
        await process.WaitForExitAsync().WaitAsync(Deadline);
        Assert.Equal(2, process.ExitCode);
        Assert.Empty(await process.StandardOutput.ReadToEndAsync());
        var message = await process.StandardError.ReadToEndAsync();
        Assert.Contains("Invalid OpenKern configuration", message);
        Assert.DoesNotContain(Credential, message);
        Assert.DoesNotContain("password", message);
    }

    [Fact]
    public async Task StdioEmitsOnlyProtocolJsonAndExitsCleanlyAtEofWithDefaultSettings()
    {
        using var process = Process.Start(StartInfo())!;
        try
        {
            await process.StandardInput.WriteLineAsync("""
                {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"smoke","version":"1"}}}
                """);
            using var reply = JsonDocument.Parse((await process.StandardOutput.ReadLineAsync().WaitAsync(Deadline))!);
            var result = reply.RootElement.GetProperty("result");
            Assert.Equal("2025-11-25", result.GetProperty("protocolVersion").GetString());
            Assert.True(result.GetProperty("capabilities").TryGetProperty("tools", out _));
            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
            using var discovery = JsonDocument.Parse((await process.StandardOutput.ReadLineAsync().WaitAsync(Deadline))!);
            var tools = discovery.RootElement.GetProperty("result").GetProperty("tools");
            Assert.Equal(9, tools.GetArrayLength());
            Assert.All(tools.EnumerateArray(), t => Assert.True(t.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()));
            process.StandardInput.Close();
            await process.WaitForExitAsync().WaitAsync(Deadline);
            Assert.Equal(0, process.ExitCode);
            Assert.Empty(await process.StandardOutput.ReadToEndAsync());
            Assert.Empty(await process.StandardError.ReadToEndAsync());
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }

    private static ProcessStartInfo StartInfo()
    {
        var info = new ProcessStartInfo("dotnet")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, ArgumentList = { McpTestClient.Server }
        };
        foreach (var key in info.Environment.Keys.Where(k => k.StartsWith("OpenKern", StringComparison.OrdinalIgnoreCase)).ToArray())
            info.Environment.Remove(key);
        info.Environment["OpenKern__BaseUrl"] = Loopback.AbsoluteUri;
        info.Environment["OpenKern__AccessToken"] = Credential;
        return info;
    }

    [Fact]
    public async Task ProtectsCredentialsRefusesRedirectsAndBoundsResponses()
    {
        var requests = new ConcurrentQueue<string>();
        var diagnostics = new ConcurrentQueue<string>();
        static object Catalog(string label) => new
        {
            canCreateWorkspace = false,
            workspaces = new[]
            {
                new { workspaceId = Guid.NewGuid(), label, appearance = (string?)null, workspaceActions = Array.Empty<string>() }
            }
        };
        await using var app = await Listen(async context =>
        {
            requests.Enqueue(context.Request.Headers.Authorization.ToString());
            var response = context.Response;
            switch (requests.Count)
            {
                case 1:
                    response.StatusCode = 401;
                    await response.WriteAsync("private trace " + Credential);
                    break;
                case 2:
                    response.Redirect("/untrusted");
                    break;
                case 3:
                    response.StatusCode = 502;
                    await response.WriteAsync("private trace " + Credential);
                    break;
                case 4:
                    await response.WriteAsJsonAsync(Catalog(Credential));
                    break;
                case 5:
                    await response.WriteAsJsonAsync(Catalog(new string('y', 270000)));
                    break;
                case 6:
                    await response.WriteAsync(new string('z', 2200000));
                    break;
                case 7:
                    response.StatusCode = 422;
                    response.ContentType = "application/problem+json";
                    await response.WriteAsync(JsonSerializer.Serialize(new
                    {
                        code = "invalid_definition",
                        errors = new[] { new { code = "invalid", path = "/", message = new string('x', 270000) } }
                    }));
                    break;
                default:
                    await response.WriteAsync("private trace");
                    break;
            }
        });
        await using (var client = await McpTestClient.StartAsync(Address(app), Credential, stderr: diagnostics.Enqueue))
        {
            foreach (var code in new[] { "unauthenticated", "api_error", "api_error", "invalid_response",
                         "result_too_large", "result_too_large", "result_too_large", "invalid_response" })
                AssertError(await client.CallToolAsync("list_workspaces"), code);
            await app.StopAsync();
            AssertError(await client.CallToolAsync("list_workspaces"), "unavailable");
        }
        Assert.Equal(8, requests.Count);
        Assert.All(requests, auth => Assert.Equal("Bearer " + Credential, auth));
        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task CancellationAndTimeoutAbortHttpAndKeepTheSessionUsable()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var aborted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        await using var app = await Listen(async context =>
        {
            if (Interlocked.Increment(ref attempts) > 2)
            {
                await context.Response.WriteAsJsonAsync(new { canCreateWorkspace = false, workspaces = Array.Empty<object>() });
                return;
            }
            started.TrySetResult();
            using var registration = context.RequestAborted.Register(() => aborted.TrySetResult());
            await Task.Delay(Timeout.Infinite, context.RequestAborted);
        });
        await using var client = await McpTestClient.StartAsync(Address(app), Credential, seconds: 2);
        using var cancellation = new CancellationTokenSource();
        var pending = client.CallToolAsync("list_workspaces", cancellationToken: cancellation.Token);
        await started.Task.WaitAsync(Deadline);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.AsTask());
        await aborted.Task.WaitAsync(Deadline);
        AssertError(await client.CallToolAsync("list_workspaces"), "timeout");
        var result = await client.CallToolAsync("list_workspaces");
        Assert.False(result.IsError);
        Assert.Empty(result.StructuredContent!.Value.GetProperty("workspaces").EnumerateArray());
    }

    [Fact]
    public async Task CapsConcurrentWorkAndNeverQueuesExcessCalls()
    {
        var full = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        await using var app = await Listen(async context =>
        {
            if (Interlocked.Increment(ref count) == 8) full.SetResult();
            await release.Task.WaitAsync(context.RequestAborted);
            await context.Response.WriteAsJsonAsync(new { canCreateWorkspace = false, workspaces = Array.Empty<object>() });
        });
        await using var client = await McpTestClient.StartAsync(Address(app), Credential);
        var calls = Enumerable.Range(0, 8).Select(_ => client.CallToolAsync("list_workspaces").AsTask()).ToArray();
        try
        {
            await full.Task.WaitAsync(Deadline);
            AssertError(await client.CallToolAsync("list_workspaces").AsTask().WaitAsync(Deadline), "rate_limited");
        }
        finally
        {
            release.TrySetResult();
        }
        Assert.All(await Task.WhenAll(calls), result => Assert.False(result.IsError));
        Assert.Equal(8, count);
    }

    [Fact]
    public async Task WritesEncodeTransitionKeysAndNeverRetryOrAcceptInvalidReceipts()
    {
        var workspaceId = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        const string transition = "../archive?x=3&transition=other";
        var requests = new ConcurrentQueue<(string Path, string Transition, string Receipt)>();
        await using var app = await Listen(async context =>
        {
            var request = context.Request;
            requests.Enqueue((request.Path.Value!, request.Query["transition"].ToString(),
                request.Headers["Idempotency-Key"].ToString()));
            context.Response.StatusCode = requests.Count == 1 ? 503 : 200;
            await context.Response.WriteAsJsonAsync(new { });
        });
        await using var client = await McpTestClient.StartAsync(Address(app), Credential, writes: true);
        var args = new Dictionary<string, object?>
        {
            ["workspaceId"] = workspaceId, ["documentId"] = documentId, ["requestId"] = requestId,
            ["expectedRevision"] = 1, ["transition"] = transition
        };
        AssertError(await client.CallToolAsync("execute_transition", args), "api_error");
        Assert.Single(requests);
        AssertError(await client.CallToolAsync("execute_transition", args), "invalid_response");
        Assert.Equal(2, requests.Count);
        Assert.All(requests, request => Assert.Equal(
            ($"/api/workspaces/{workspaceId}/documents/{documentId}/transitions", transition, requestId.ToString()),
            request));
    }

    private static async Task<WebApplication> Listen(RequestDelegate handler)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        app.Run(handler);
        await app.StartAsync();
        return app;
    }

    private static Uri Address(WebApplication app) => new(Assert.Single(app.Urls));

    private static void AssertError(CallToolResult result, string code)
    {
        Assert.True(result.IsError);
        var data = result.StructuredContent!.Value;
        Assert.Equal(code, data.GetProperty("code").GetString());
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        Assert.True(JsonElement.DeepEquals(data, JsonSerializer.Deserialize<JsonElement>(text)));
        Assert.DoesNotContain(Credential, text);
        Assert.DoesNotContain("private trace", text);
    }
}
