using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingCheckReauthorizesTheOriginalIssuerAfterRestart(bool replaceIssuer)
    {
        await using var receiver = await WorkflowReceiver.Start();
        await using var api = fixture.OpenHost(false);
        var workspace = await Activate(api, Example("issue-tracker"), receiver);
        using var editor = api.As("lukas", "issue-editors", "issue-admins");
        await GrantRole(editor, $"/api/workspaces/{workspace}/role-assignments", Binding("lukas", "editor"));
        var document = await CreateIssue(editor, workspace, "Review after restart");
        var url = DocumentUrl(workspace, document);
        await Transition(editor, url, "start", 1);
        var pending = await Write(editor, HttpMethod.Post, url + "/transitions/close",
            new { expectedRevision = 2, fields = new { resolution = "Reviewed" } }, HttpStatusCode.Accepted);
        var attempt = url + "/attempts/" + pending.GetProperty("attemptId").GetGuid();

        const string authorityAlias = "https://discovery.example.test";
        var issuer = replaceIssuer ? "https://replacement.example.test" : WorkspaceApiHost.Issuer;
        var discovery = new RestartedDiscovery(issuer, !replaceIssuer);
        await using var factory = fixture.OpenHost();
        factory.StartupSettings[$"Destinations:{workspace}:issue-review:Endpoint"] = receiver.BaseAddress + "/check";
        factory.StartupSettings[$"Destinations:{workspace}:issue-review:ReceiverSubject"] = "purchasing";
        factory.StartupSettings[$"Destinations:{workspace}:issue-reporting:Endpoint"] =
            receiver.BaseAddress + "/notify";
        await using var worker = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Authentication:Authority", authorityAlias);
            builder.ConfigureServices(services => services.PostConfigure<JwtBearerOptions>(
                JwtBearerDefaults.AuthenticationScheme, options => options.ConfigurationManager = discovery));
        });
        Assert.Equal(authorityAlias, worker.Services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme).Authority);
        var first = await receiver.NextCheck();
        first.Response.SetResult(new WorkflowReceiver.Reply(200, true));
        if (!replaceIssuer)
        {
            var retry = await receiver.NextCheck();
            Assert.Equal(first.Id, retry.Id);
            Assert.Equal("pending", String(await editor.GetFromJsonAsync<JsonElement>(attempt), "status"));
            Assert.Equal(2, Revision(await editor.GetFromJsonAsync<JsonElement>(url)));
            Assert.Equal(0L, await NotificationCount(workspace, document));
            retry.Response.SetResult(new WorkflowReceiver.Reply(200, true));
        }

        var result = await WaitForAttempt(editor, attempt, replaceIssuer ? "cancelled" : "accepted");
        if (replaceIssuer) Assert.Equal("permission_revoked", String(result, "reason"));
        var current = await editor.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal(replaceIssuer ? "inProgress" : "done", String(current, "state"));
        Assert.Equal(replaceIssuer ? 2 : 3, Revision(current));
        Assert.Equal(replaceIssuer ? 0L : 1L, await NotificationCount(workspace, document));
    }

    private sealed class RestartedDiscovery(string issuer, bool temporarilyUnavailable)
        : IConfigurationManager<OpenIdConnectConfiguration>
    {
        private int attempts;

        public Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (temporarilyUnavailable && Interlocked.Increment(ref attempts) == 1)
                throw new InvalidOperationException("Test discovery is temporarily unavailable.");
            return Task.FromResult(new OpenIdConnectConfiguration { Issuer = issuer });
        }

        public void RequestRefresh()
        {
        }
    }
}