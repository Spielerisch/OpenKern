using System.Globalization;
using System.Security.Claims;
using BlazorBlueprint.Components;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenKern.Client;
using OpenKern.Client.Configuration;
using Xunit;

namespace OpenKern.Tests;

public sealed class BrowserSignInTests
{
    [Theory]
    [InlineData(false, false, "en", "configure OpenKern", "Language")]
    [InlineData(true, false, "en", "Sign in to open your workspaces", "Language")]
    [InlineData(true, true, "en", "Sign in again to continue", "Language")]
    [InlineData(true, false, "de-CH", "Melden Sie sich an", "Sprache")]
    public async Task ProtectedDeepLinkRendersWithoutConstructingWorkspaceClients(bool configured, bool renew,
        string culture, string message, string languageLabel)
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        var builder = WebApplication.CreateBuilder();
        var services = builder.Services;
        services.AddRazorComponents();
        services.AddBlazorBlueprintComponents();
        services.AddAuthorizationCore();
        services.AddSingleton<NavigationManager>(new IssueNavigation());
        services.AddSingleton(new ClientAuthentication(configured));
        services.AddSingleton<AuthenticationStateProvider>(new SignedOut());
        var session = new ApiSession();
        session.SetSignInRequired(renew);
        services.AddSingleton(session);
        await using var app = builder.Build();
        await using var scope = app.Services.CreateAsyncScope();
        await using var renderer = new HtmlRenderer(scope.ServiceProvider,
            scope.ServiceProvider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<App>()).ToHtmlString());
        Assert.Contains(message, html);
        Assert.Contains($"aria-label=\"{languageLabel}\"", html);
        Assert.DoesNotContain("board-frame", html);
    }

    private sealed class SignedOut : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync()
        {
            return Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity())));
        }
    }

    private sealed class IssueNavigation : NavigationManager
    {
        public IssueNavigation()
        {
            Initialize("https://openkern.example/",
                $"https://openkern.example/workspaces/{Guid.NewGuid()}?view=myOpenIssues&issue={Guid.NewGuid()}");
        }
    }
}
