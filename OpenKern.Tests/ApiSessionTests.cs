using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using OpenKern.Client.Configuration;
using Xunit;

namespace OpenKern.Tests;

public sealed class ApiSessionTests
{
    [Fact]
    public async Task MissingTokenPromptsForSignInBeforeSendingTheWrite()
    {
        var api = new Uri("https://openkern.example/api/");
        var session = new ApiSession();
        var transport = new RespondWith(HttpStatusCode.OK);
        var bearer = new AuthorizationMessageHandler(new MissingToken(), new TestNavigation());
        bearer.ConfigureHandler([api.AbsoluteUri], ["openkern-api"]);
        bearer.InnerHandler = transport;
        using var client = new HttpMessageInvoker(new ApiSessionHandler(session, api) { InnerHandler = bearer });
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(api, "workspaces"));
        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync(request, default));
        Assert.Equal(HttpStatusCode.Unauthorized, failure.StatusCode);
        Assert.True(session.SignInRequired);
        Assert.Equal(0, transport.Sends);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, true)]
    [InlineData(HttpStatusCode.Forbidden, false)]
    [InlineData(HttpStatusCode.NotFound, false)]
    public async Task OnlyAnAuthenticationChallengeInterruptsTheSession(HttpStatusCode status, bool requiresSignIn)
    {
        var api = new Uri("https://openkern.example/api/");
        var session = new ApiSession();
        var notifications = 0;
        session.Changed += () => notifications++;
        var transport = new RespondWith(status);
        using var client = new HttpMessageInvoker(new ApiSessionHandler(session, api) { InnerHandler = transport });
        var workspaces = new Uri(api, "workspaces");
        using var write = new HttpRequestMessage(HttpMethod.Post, workspaces);
        using var response = await client.SendAsync(write, default);
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(requiresSignIn, session.SignInRequired);
        Assert.Equal(requiresSignIn ? 1 : 0, notifications);
        Assert.Equal(1, transport.Sends);

        if (requiresSignIn)
        {
            using var blocked = new HttpRequestMessage(HttpMethod.Get, workspaces);
            var failure = await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync(blocked, default));
            Assert.Equal(HttpStatusCode.Unauthorized, failure.StatusCode);
            Assert.Equal(1, transport.Sends);
            session.SetSignInRequired(false);
            Assert.Equal(1, transport.Sends);
        }

        using var read = new HttpRequestMessage(HttpMethod.Get, workspaces);
        using var next = await client.SendAsync(read, default);
        Assert.Equal(2, transport.Sends);
    }

    [Theory]
    [InlineData("https://another.example/api/workspaces")]
    [InlineData("https://openkern.example/workspaces")]
    public async Task WorkspaceCallsAreRestrictedToTheConfiguredApi(string url)
    {
        var transport = new RespondWith(HttpStatusCode.OK);
        var api = new Uri("https://openkern.example/api/");
        using var client = new HttpMessageInvoker(new ApiSessionHandler(new ApiSession(), api) { InnerHandler = transport });
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendAsync(request, default));
        Assert.Equal(0, transport.Sends);
    }

    private sealed class RespondWith(HttpStatusCode status) : HttpMessageHandler
    {
        public int Sends { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Sends++;
            return Task.FromResult(new HttpResponseMessage(status));
        }
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation()
        {
            Initialize("https://openkern.example/", "https://openkern.example/");
        }
    }

    private sealed class MissingToken : IAccessTokenProvider
    {
        public ValueTask<AccessTokenResult> RequestAccessToken()
        {
            return RequestAccessToken(new AccessTokenRequestOptions());
        }

        public ValueTask<AccessTokenResult> RequestAccessToken(AccessTokenRequestOptions options)
        {
            return ValueTask.FromResult(new AccessTokenResult(AccessTokenResultStatus.RequiresRedirect, null!,
                "authentication/login",
                new InteractiveRequestOptions
                    { Interaction = InteractionType.GetToken, ReturnUrl = "https://openkern.example/" }));
        }
    }
}
