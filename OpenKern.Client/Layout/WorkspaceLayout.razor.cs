using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using OpenKern.Client.Components.DocumentsAndRelationships.Documents.DataAccess;
using OpenKern.Client.Components.QueriesAndExport.Views.Contracts;
using OpenKern.Client.Components.QueriesAndExport.Views.DataAccess;
using OpenKern.Client.Pages;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.QueriesAndExport.Views.Contracts;

namespace OpenKern.Client.Layout;

public partial class WorkspaceLayout : IDisposable
{
    [CascadingParameter] private RouteData Route { get; set; } = null!;
    [CascadingParameter] private ClaimsPrincipal User { get; set; } = null!;
    [Inject] private IWorkspaceDirectory Directory { get; set; } = null!;
    [Inject] private DocumentWorkspaceClient Documents { get; set; } = null!;
    [Inject] private PrivateViewStore Presets { get; set; } = null!;
    [SupplyParameterFromQuery] private string? Section { get; set; }
    [SupplyParameterFromQuery] private string? Type { get; set; }
    [SupplyParameterFromQuery] private string? View { get; set; }
    [SupplyParameterFromQuery] private string? Private { get; set; }
    [SupplyParameterFromQuery] private string? Scope { get; set; }

    internal object ConfigurationNavigation { get; } = new();
    internal WorkspaceCatalog? Catalog { get; private set; }
    internal WorkspaceEntry? Workspace { get; private set; }
    internal DocumentTypeEntry[] Types { get; private set; } = [];
    internal IReadOnlyList<SharedViewEntry> Views { get; private set; } = [];
    internal IReadOnlyList<PrivateView> PrivateViews { get; private set; } = [];
    internal (Guid Id, DocumentTableQuery Query)? WorkingView { get; set; }
    internal bool StorageUnavailable { get; private set; }
    internal ActorIdentity? Actor => Catalog is { Issuer: { Length: > 0 } issuer, Subject: { Length: > 0 } subject }
        ? new ActorIdentity(issuer, subject) : null;

    private string? Account => User.FindFirst("name")?.Value ?? User.FindFirst("preferred_username")?.Value ??
                               User.Identity?.Name ?? User.FindFirst("sub")?.Value ?? Catalog?.Subject;
    internal bool CanManageViews => Workspace is { } entry && entry.WorkspaceActions.Contains("readDefinition") &&
                                    entry.WorkspaceActions.Contains("editDefinition");
    private string? SelectedPrivateType => Guid.TryParse(Private, out var id) &&
        PrivateViews.FirstOrDefault(v => v.Id == id) is { } preset
            ? preset.Query?.TypeId ?? Views.FirstOrDefault(v => v.ViewId == preset.SourceViewId)?.TypeId : null;

    private bool Configuring => Route.PageType == typeof(Components.WorkspacesAndDefinitions.DefinitionProposals.Pages.WorkspaceSetup);
    private bool _lastConfiguring;
    private bool Browsing => Route.PageType == typeof(Home);
    private Guid? WorkspaceId => Route.RouteValues.TryGetValue("WorkspaceId", out var value) ? value as Guid? : null;
    private string WorkspacePath => $"workspaces/{WorkspaceId:D}";
    private CancellationTokenSource? _pending;
    private Guid? _lastWorkspace;
    private bool _initialized;
    private string? _error;
    private string? _failedLocation;

    protected override Task OnParametersSetAsync()
    {
        if (_initialized && WorkspaceId == _lastWorkspace && Configuring == _lastConfiguring && (_error is null || Navigation.Uri == _failedLocation))
            return Task.CompletedTask;
        _initialized = true;
        WorkingView = null;
        _lastWorkspace = WorkspaceId;
        _lastConfiguring = Configuring;
        return ReloadAsync();
    }

    private string TypeUrl(DocumentTypeEntry type)
    {
        var query = "?type=" + Uri.EscapeDataString(type.TypeId);
        if (type.CanBrowse) return WorkspacePath + query;
        var source = Browsing ? new Uri(Navigation.Uri).Query : "";
        return WorkspacePath + "/records/new" + query + "&source=" + Uri.EscapeDataString(source);
    }

    internal async Task ReloadAsync()
    {
        _pending?.Cancel();
        using var request = new CancellationTokenSource();
        _pending = request;
        var ct = request.Token;
        var workspaceId = WorkspaceId;
        Catalog = null;
        Workspace = null;
        Views = [];
        Types = [];
        PrivateViews = [];
        StorageUnavailable = false;
        _error = null;
        StateHasChanged();
        try
        {
            var language = CultureInfo.CurrentUICulture.Name;
            var catalog = await Directory.ListWorkspacesAsync(language.Length == 0 ? null : language, ct);
            ct.ThrowIfCancellationRequested();
            Catalog = catalog;
            if (workspaceId is not { } id) return;
            Workspace = catalog.Workspaces.FirstOrDefault(entry => entry.WorkspaceId == id);
            if (Workspace is null)
            {
                if (Configuring) return;
                _error = "This workspace is unavailable to you.";
                _failedLocation = Navigation.Uri;
                return;
            }

            var views = await Directory.ListViewsAsync(id, language.Length == 0 ? null : language, ct);
            var types = await Documents.TypesAsync(id, ct);
            ct.ThrowIfCancellationRequested();
            Views = views;
            Types = types;
            // Browsing also refreshes owner-scoped presets after a save or a page change.
            if (!Browsing) await ReadPrivateViewsAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            if (ct.IsCancellationRequested) return;
            if (ex is HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.NotFound })
                AccessUnavailable();
            else
            {
                _error = "Couldn’t load workspace data. Check the API connection and try again.";
                _failedLocation = Navigation.Uri;
            }
        }
        finally
        {
            if (_pending == request)
            {
                _pending = null;
                StateHasChanged();
            }
        }
    }

    internal void AccessUnavailable()
    {
        Catalog = null;
        Workspace = null;
        Views = [];
        Types = [];
        PrivateViews = [];
        _error = "This workspace or view is unavailable to you.";
        _failedLocation = Navigation.Uri;
        StateHasChanged();
    }

    internal async Task ReadPrivateViewsAsync(CancellationToken ct)
    {
        if (Actor is not { } actor || Workspace is not { } workspace) return;
        try
        {
            var presets = await Presets.ListAsync(actor, workspace.WorkspaceId, ct);
            ct.ThrowIfCancellationRequested();
            if (Workspace != workspace) return;
            PrivateViews = presets.Where(p => p.Query is { } query
                ? Types.Any(t => t.TypeId == query.TypeId && t.CanBrowse)
                : Views.Any(v => v.ViewId == p.SourceViewId)).ToArray();
            StorageUnavailable = false;
        }
        catch (JSException)
        {
            ct.ThrowIfCancellationRequested();
            if (Workspace != workspace) return;
            PrivateViews = [];
            StorageUnavailable = true;
        }
        StateHasChanged();
    }

    public void Dispose()
    {
        _pending?.Cancel();
        _pending = null;
    }
}
