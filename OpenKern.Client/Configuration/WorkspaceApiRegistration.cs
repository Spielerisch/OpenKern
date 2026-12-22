using OpenKern.Client.Components.QueriesAndExport.Exports.DataAccess;
using OpenKern.Client.Components.WorkflowAndDelivery.Destinations.DataAccess;
using OpenKern.Client.Components.WorkspacesAndDefinitions.Themes.DataAccess;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using OpenKern.Client.Components.DocumentsAndRelationships.Documents.DataAccess;
using OpenKern.Client.Components.QueriesAndExport.Views.Contracts;
using OpenKern.Client.Components.QueriesAndExport.Search.DataAccess;
using OpenKern.Client.Components.QueriesAndExport.Views.DataAccess;
using OpenKern.Client.Components.WorkflowAndDelivery.TransitionAttempts.DataAccess;
using OpenKern.Client.Components.WorkspacesAndDefinitions.DefinitionProposals.DataAccess;
using OpenKern.Components.QueriesAndExport.Views.Contracts;

namespace OpenKern.Client.Configuration;

internal sealed record ClientAuthentication(bool Enabled)
{
    public Uri? ThemeAsset { get; init; }
}

internal static class WorkspaceApiRegistration
{
    internal static void AddWorkspaceApi(this WebAssemblyHostBuilder builder)
    {
        var config = builder.Configuration;
        var api = new Uri(new Uri(builder.HostEnvironment.BaseAddress),
            (config["ApiBaseUrl"] ?? "api/").TrimEnd('/') + "/");
        if ((api.Scheme != Uri.UriSchemeHttps && api.Scheme != Uri.UriSchemeHttp) || api.Query.Length != 0 ||
            api.Fragment.Length != 0)
            throw new InvalidOperationException("ApiBaseUrl must be an HTTP(S) base URL without a query or fragment.");

        var authority = config["Oidc:Authority"];
        var clientId = config["Oidc:ClientId"];
        var scope = config["Oidc:ApiScope"];
        var enabled = !string.IsNullOrWhiteSpace(authority) && !string.IsNullOrWhiteSpace(clientId);
        builder.Services.AddSingleton(new ClientAuthentication(enabled) { ThemeAsset = new Uri(api, "../assets/openkern-theme.json") });
        builder.Services.AddScoped<ApiSession>();
        if (!enabled) return;

        builder.Services.AddOidcAuthentication(options =>
        {
            options.ProviderOptions.Authority = authority;
            options.ProviderOptions.ClientId = clientId;
            options.ProviderOptions.ResponseType = "code";
            if (!string.IsNullOrWhiteSpace(scope)) options.ProviderOptions.DefaultScopes.Add(scope);
        });

        builder.Services.AddScoped(provider =>
        {
            var handler = new AuthorizationMessageHandler(provider.GetRequiredService<IAccessTokenProvider>(),
                provider.GetRequiredService<NavigationManager>());
            handler.ConfigureHandler([api.AbsoluteUri], string.IsNullOrWhiteSpace(scope) ? null : [scope]);
            handler.InnerHandler = new HttpClientHandler();
            var session = new ApiSessionHandler(provider.GetRequiredService<ApiSession>(), api)
                { InnerHandler = handler };
            return new HttpClient(session) { BaseAddress = api };
        });
        builder.Services.AddScoped<InstallationThemeClient>();
        builder.Services.AddScoped<IssueDetailReader>();
        builder.Services.AddScoped<DocumentWorkspaceClient>();
        builder.Services.AddScoped<TransitionRequests>();
        builder.Services.AddScoped<DestinationClient>();
        builder.Services.AddScoped<WorkspaceDirectory>();
        builder.Services.AddScoped<CsvClient>();
        builder.Services.AddScoped<WorkspaceSearchClient>();
        builder.Services.AddScoped<PrivateViewStore>();
        builder.Services.AddScoped<InitialProposalClient>();
        builder.Services.AddScoped<StudioDraftStorage>();
        builder.Services.AddScoped<IWorkspaceDirectory>(services => services.GetRequiredService<WorkspaceDirectory>());
        builder.Services.AddScoped<ISavedViewPages>(services => services.GetRequiredService<WorkspaceDirectory>());
    }
}