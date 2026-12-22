using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using OpenKern.Client.Components.DocumentsAndRelationships.Documents.DataAccess;
using OpenKern.Client.Components.QueriesAndExport.Views.Components;
using OpenKern.Client.Components.QueriesAndExport.Views.DataAccess;
using OpenKern.Client.Components.QueriesAndExport.Views.Contracts;
using OpenKern.Client.Configuration;
using OpenKern.Client.Layout;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.QueriesAndExport.Views.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Client.Components.QueriesAndExport.Views.Pages;

public partial class WorkspaceBrowser
{
    private const int PageSize = 50;

    // Keep only receipt IDs for this workspace and signed-in component. Opening a
    // card again uses the same permission-checked attempt URL as a browser reload.
    private readonly Dictionary<Guid, Guid> _receipts = [];
    private ArchivePage? _archive;
    private string? _boardNotice;
    private CancellationTokenSource? _boardWatch;
    [CascadingParameter] private WorkspaceLayout Shell { get; set; } = null!;

    [Parameter] public Guid? WorkingId { get; set; }
    private DocumentTableQuery? Temporary => Shell.WorkingView is { } working && working.Id == WorkingId &&
        working.Query.TypeId == TypeId ? working.Query : null;
    private bool _editingQuery;
    private string _querySection = "Customize view";
    private bool CanSavePrivate => Shell.Actor is not null && !Shell.StorageUnavailable;

    private void EditQuery(string section)
    {
        _querySection = section;
        _editingQuery = true;
    }

    private void OpenPrivateEditor()
    {
        if (View is not null && ActivePrivate?.Query is null) _editingPrivate = true;
        else EditQuery(ActivePrivate is null ? "Save private view" : "Edit private view");
    }

    private List<(string Url, string Label, string Group)> ViewOptions(DocumentTypeEntry type)
    {
        var options = new List<(string Url, string Label, string Group)>();
        if (type.CanBrowse) options.Add((CollectionUrl(type.TypeId), UiText.Get("All documents"), ""));
        options.AddRange(Shell.Views.Where(v => v.TypeId == type.TypeId)
            .Select(v => (ViewUrl(v.ViewId), v.Label, UiText.Get("Team views"))));
        options.AddRange(Shell.PrivateViews.Where(v => PrivateType(v) == type.TypeId)
            .Select(v => (PrivateUrl(v.Id), v.Name, UiText.Get("Private views"))));
        if (Temporary is not null) options.Add((SelectedViewUrl, UiText.Get("Unsaved view"), ""));
        return options;
    }
    private DocumentTableQuery? TableQuery => TypeId is not null ? Temporary : ActivePrivate?.Query;
    private string? PrivateType(PrivateView view) => view.Query?.TypeId ??
        Shell.Views.FirstOrDefault(entry => entry.ViewId == view.SourceViewId)?.TypeId;
    private string SelectedViewUrl => ActivePrivate is { } preset ? PrivateUrl(preset.Id) :
        View is { } view ? ViewUrl(view.ViewId) : Temporary is null ? CollectionUrl(TypeId!) : CurrentUrl(null, 1);

    private bool _editingPrivate;
    private string? _error;
    private ElementReference _heading;
    private Guid? _lastIssue;
    private bool _loading, _focusHeading;
    private CancellationTokenSource? _pending;
    private Guid? _receiptWorkspace;
    private (Guid? Workspace, string? View, string? Private, string? Type, bool Archive, int Page, Guid? Working, string? Search)? _request;
    private ViewPage? _result;
    private Guid? _returnFocus;
    [Inject] private DocumentWorkspaceClient Documents { get; set; } = null!;
    [Parameter] public string? TypeId { get; set; }
    [Parameter] public bool ArchiveScope { get; set; }
    private DocumentTypeEntry? DocumentType => Shell.Types.FirstOrDefault(t => t.TypeId == (TypeId ?? ActivePrivate?.Query?.TypeId ?? View?.TypeId));

    private string SourceQuery => Uri.EscapeDataString(Navigation.ToAbsoluteUri(Navigation.Uri).Query);

    [Inject] private IJSRuntime Js { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;
    [Inject] private ISavedViewPages Pages { get; set; } = null!;
    [Parameter] public string? PrivateId { get; set; }
    [Parameter] public Guid? WorkspaceId { get; set; }
    [Parameter] public Guid? AttemptId { get; set; }
    [Parameter] public Guid? IssueId { get; set; }
    [Parameter] public string? ViewId { get; set; }
    [Parameter] public string? Move { get; set; }
    [Parameter] public string? LayoutMode { get; set; }
    [Parameter] public string? SearchText { get; set; }
    [Parameter] public string? PageNumber { get; set; }

    private int Page =>
        int.TryParse(PageNumber, out var page) && page > 0 && page <= int.MaxValue / PageSize ? page : 1;

    private int Offset => (Page - 1) * PageSize;
    private PrivateView? ActivePrivate =>
        Guid.TryParse(PrivateId, out var id) ? Shell.PrivateViews.FirstOrDefault(v => v.Id == id) : null;

    private string? SourceViewId => PrivateId is null ? ViewId : ActivePrivate?.SourceViewId;
    private SharedViewEntry? View => Shell.Views.FirstOrDefault(v => v.ViewId == SourceViewId);
    private string? _preferredLayout;
    private string EffectiveLayout => _result?.Presentation?.Lanes.Count == 0 ? "table" :
        LayoutMode is "table" or "board" ? LayoutMode :
        ActivePrivate?.Layout ?? _preferredLayout ?? (TypeId is null ? "board" : "table");
    private bool HasView => PrivateId is not null || ViewId is not null;

    private string Title => ArchiveScope && WorkspaceId.HasValue ? UiText.Get("Archive section") :
        DocumentType is { } type ? type.Label : TypeId is not null ? UiText.Get("Documents") :
        PrivateId is not null ? ActivePrivate?.Name ?? UiText.Get("Private view") :
        View?.Label ?? (ViewId is not null ? UiText.Get("Shared view") : Shell.Workspace?.Label) ?? UiText.Get("Workspaces");

    public void Dispose()
    {
        StopWatchingBoard();
        _pending?.Cancel();
        _pending = null;
    }

    private string ArchiveUrl(string? type = null, int page = 1)
    {
        return $"{WorkspaceUrl(WorkspaceId!.Value)}?scope=archive" +
               (type is null ? "" : "&type=" + Uri.EscapeDataString(type)) +
               (page > 1 ? $"&page={page}" : "") + SearchSuffix;
    }

    private void SelectArchiveType(ChangeEventArgs args)
    {
        Navigation.NavigateTo(ArchiveUrl(args.Value is string { Length: > 0 } type ? type : null));
    }

    private static string LayoutAndPage(string? layout, int page) =>
        (layout is "table" or "board" ? $"&layout={layout}" : "") + (page > 1 ? $"&page={page}" : "");

    private string CollectionUrl(string type, int page = 1, string? layout = null)
    {
        return $"{WorkspaceUrl(WorkspaceId!.Value)}?type={Uri.EscapeDataString(type)}" + LayoutAndPage(layout, page);
    }

    private string RecordUrl(Guid id) => $"workspaces/{WorkspaceId:D}/records/{id:D}?source={SourceQuery}";

    private string NewUrl(string type)
    {
        var url =
            $"{WorkspaceUrl(WorkspaceId!.Value)}/records/new?type={Uri.EscapeDataString(type)}&source={SourceQuery}";
        var presentation = _result?.Presentation;
        var filter = presentation?.FilterMatch == "all"
            ? presentation.Filters.FirstOrDefault(f => f.Actor == "subject" && f.Operator == "equals")
            : null;
        return filter?.Field is { } field ? url + "&subjectField=" + Uri.EscapeDataString(field) : url;
    }

    private static string WorkspaceUrl(Guid id)
    {
        return $"workspaces/{id:D}";
    }

    private string ViewUrl(string id, string? layout = null, int page = 1)
    {
        return $"{WorkspaceUrl(WorkspaceId!.Value)}?view={Uri.EscapeDataString(id)}" + LayoutAndPage(layout, page);
    }

    private string PrivateUrl(Guid id, string? layout = null, int page = 1)
    {
        return $"{WorkspaceUrl(WorkspaceId!.Value)}?private={id:D}" + LayoutAndPage(layout, page);
    }

    private string SearchSuffix => string.IsNullOrEmpty(SearchText) ? "" : "&q=" + Uri.EscapeDataString(SearchText);

    private void Search(string text)
    {
        Navigation.NavigateTo(Navigation.GetUriWithQueryParameters(new Dictionary<string, object?>
        {
            ["page"] = null, ["q"] = string.IsNullOrWhiteSpace(text) ? null : text,
            ["issue"] = null, ["move"] = null, ["attempt"] = null
        }));
    }

    private string CurrentUrl(string? layout, int page) => PageUrl(layout, page) + SearchSuffix;

    private string PageUrl(string? layout, int page)
    {
        if (TypeId is not null) return CollectionUrl(TypeId, page, layout) + (Temporary is null ? "" : $"&working={WorkingId:D}");
        return ActivePrivate is { } preset
            ? PrivateUrl(preset.Id, layout, page)
            : ViewUrl(ViewId!, layout, page);
    }

    private Task ApplyQueryAsync(DocumentTableQuery query)
    {
        _editingQuery = false;
        var id = Guid.NewGuid();
        Shell.WorkingView = (id, query);
        var layout = _querySection == "Table columns" ? "table" : EffectiveLayout;
        Navigation.NavigateTo(CollectionUrl(query.TypeId, layout: layout) + $"&working={id:D}" + SearchSuffix);
        return Task.CompletedTask;
    }

    [Inject] private PrivateViewStore PrivateStore { get; set; } = null!;

    private async Task RememberLayoutAsync(string layout)
    {
        if (ActivePrivate is not null || Shell.Actor is not { } actor || WorkspaceId is not { } workspace ||
            _result?.Presentation is not { Lanes.Count: > 0 } presentation) return;

        _preferredLayout = layout;
        await PrivateStore.SaveLayoutAsync(actor, workspace, presentation.TypeId, layout);
    }

    private async Task RemoveUnavailablePrivateAsync()
    {
        if (ActivePrivate is not { Query: { } query } preset || WorkspaceId is not { } workspace ||
            Shell.Actor is not { } actor) return;
        try
        {
            await PrivateStore.DeleteAsync(actor, workspace, preset.Id);
            Navigation.NavigateTo(CollectionUrl(query.TypeId), new NavigationOptions { ReplaceHistoryEntry = true, HistoryEntryState = "private-view-deleted" });
        }
        catch (JSException)
        {
            _error = "Couldn’t remove this view. Check this browser’s storage settings.";
        }
    }

    private void QueryDeleted()
    {
        _editingQuery = false;
        Navigation.NavigateTo(CollectionUrl(DocumentType!.TypeId), new NavigationOptions { ReplaceHistoryEntry = true, HistoryEntryState = "private-view-deleted" });
    }

    private Task PrivateSavedAsync(Guid id)
    {
        _editingPrivate = false;
        var url = PrivateUrl(id);
        // Saving can change the stored sort or layout while keeping the same preset and page.
        _request = null;
        if (Navigation.Uri == Navigation.ToAbsoluteUri(url).AbsoluteUri)
        {
            _boardNotice = "Private view saved.";
            return LoadAsync();
        }
        Navigation.NavigateTo(url, new NavigationOptions { HistoryEntryState = "private-view-saved" });
        return Task.CompletedTask;
    }

    private void PrivateDeleted()
    {
        _editingPrivate = false;
        Navigation.NavigateTo(ViewUrl(View!.ViewId), new NavigationOptions { ReplaceHistoryEntry = true, HistoryEntryState = "private-view-deleted" });
    }

    private static string? Tone(ElementAppearance? look)
    {
        return BoardDisplay.Color(look) is { } color ? $"--tone:{color}" : null;
    }

    private void DismissIssue()
    {
        Navigation.NavigateTo(CurrentUrl(EffectiveLayout, Page), replace: true);
    }

    private void BoardMoveSubmitted(DocumentWriteResult receipt)
    {
        if (receipt.AttemptId is { } attempt) _receipts[receipt.DocumentId] = attempt;
        else _receipts.Remove(receipt.DocumentId);
        _boardNotice = receipt.AttemptId.HasValue ? "Move submitted for review." : "Move completed.";
        DismissIssue();
    }

    protected override async Task OnParametersSetAsync()
    {
        StopWatchingBoard();
        if (IssueId.HasValue || _request != (WorkspaceId, ViewId, PrivateId, TypeId, ArchiveScope, Page, WorkingId, SearchText))
            _boardNotice = null;
        if (_receiptWorkspace != WorkspaceId)
        {
            _receipts.Clear();
            _receiptWorkspace = WorkspaceId;
        }

        if (IssueId is { } issue)
        {
            if (AttemptId is { } attempt) _receipts[issue] = attempt;
            else _receipts.Remove(issue);
        }

        // Closing the detail can return to a board whose state or permissions have changed.
        if (_lastIssue is not null && IssueId is null)
        {
            _request = null;
            _returnFocus = _lastIssue;
        }

        _lastIssue = IssueId;
        await LoadAsync();

        // Keep this history entry stable when a later layout switch changes the preference.
        if (_result?.Presentation is { Lanes.Count: > 0 } && LayoutMode is not ("board" or "table"))
            Navigation.NavigateTo(Navigation.GetUriWithQueryParameter("layout", EffectiveLayout),
                new NavigationOptions { ReplaceHistoryEntry = true, HistoryEntryState = Navigation.HistoryEntryState });
    }

    private Task RetryAsync()
    {
        return Shell.ReloadAsync();
    }

    private async Task LoadAsync()
    {
        var request = (WorkspaceId, ViewId, PrivateId, TypeId, ArchiveScope, Page, WorkingId, SearchText);
        if (_request == request) return;
        StopWatchingBoard();
        _request = request;
        _editingPrivate = _editingQuery = false;
        _pending?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _pending = cancellation;
        var ct = cancellation.Token;
        _loading = true;
        _error = null;
        _result = null;
        _archive = null;
        var language = CultureInfo.CurrentUICulture.Name;
        if (language.Length == 0) language = null;
        try
        {
            if (WorkspaceId is not { } workspace) return;
            await Shell.ReadPrivateViewsAsync(ct);
            ct.ThrowIfCancellationRequested();

            if (ArchiveScope)
            {
                var archive = await Documents.ArchivePageAsync(workspace, TypeId, Offset, ct, SearchText);
                ct.ThrowIfCancellationRequested();
                if (Page > 1 && Offset >= archive.Total)
                {
                    var last = (int)Math.Max(1L, (archive.Total + PageSize - 1) / PageSize);
                    Navigation.NavigateTo(ArchiveUrl(TypeId, last), replace: true);
                    return;
                }

                _archive = archive;
                return;
            }

            if (TypeId is null && !HasView) return;
            if (WorkingId.HasValue && Temporary is null && TypeId is not null)
            {
                Navigation.NavigateTo(CollectionUrl(TypeId), replace: true);
                return;
            }
            if (PrivateId is not null && ActivePrivate is null)
            {
                _error = Shell.StorageUnavailable
                    ? "Couldn’t open browser storage for this private view."
                    : "This private view is unavailable in this account and workspace.";
                return;
            }
            if (DocumentType?.CanBrowse != true)
            {
                _error = "This collection is unavailable to you.";
                return;
            }

            var result = await ReadPageAsync(workspace, language, ct);
            ct.ThrowIfCancellationRequested();
            if (result.Presentation is null) throw new JsonException();
            var preferred = result.Presentation.Lanes.Count > 0 && ActivePrivate is null && Shell.Actor is { } actor
                ? await PrivateStore.ReadLayoutAsync(actor, workspace, result.Presentation.TypeId, ct)
                : null;
            ct.ThrowIfCancellationRequested();
            _preferredLayout = preferred;
            _result = result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            if (ct.IsCancellationRequested) return;
            if (ActivePrivate?.Query is not null && ex is HttpRequestException { StatusCode: HttpStatusCode.Forbidden })
                _error = "This query uses a field or value that is no longer available.";
            else if (ex is HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.NotFound })
                Shell.AccessUnavailable();
            else if (ex is HttpRequestException { StatusCode: HttpStatusCode.UnprocessableEntity })
                _error = "This query uses a field or value that is no longer available.";
            else
                _error = "Couldn’t load workspace data. Check the API connection and try again.";
        }
        finally
        {
            if (_pending == cancellation)
            {
                _pending = null;
                _loading = false;
                _focusHeading = true;
            }
        }
    }

    private Task<ViewPage> ReadPageAsync(Guid workspace, string? language, CancellationToken ct)
    {
        if (TableQuery is { } custom) return Pages.QueryAsync(workspace, custom, Offset, PageSize, language, ct, SearchText);
        if (TypeId is not null) return Pages.QueryAsync(workspace, new(TypeId), Offset, PageSize, language, ct, SearchText);
        return Pages.ReadAsync(workspace, View!.ViewId, Offset, PageSize, language, ct, ActivePrivate?.SortDirection, SearchText);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_boardWatch is null && IssueId is null && WorkspaceId is { } workspace &&
            _result?.Items.Any(row => row.Capabilities?.Pending == true) == true)
            _ = WatchBoardAsync(workspace);
        if (!_focusHeading) return;
        _focusHeading = false;
        if (IssueId.HasValue) return;
        if (_returnFocus is { } id)
        {
            _returnFocus = null;
            await using var module = await Js.InvokeAsync<IJSObjectReference>("import",
                "./Components/QueriesAndExport/Views/Pages/WorkspaceBrowser.razor.js");
            await module.InvokeVoidAsync("restoreIssueFocus", id.ToString("D"));
        }
        else
        {
            await _heading.FocusAsync(true);
        }
    }

    private async Task WatchBoardAsync(Guid workspace)
    {
        using var watch = new CancellationTokenSource();
        _boardWatch = watch;
        var ct = watch.Token;
        var language = CultureInfo.CurrentUICulture.Name;
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(4));
            while (await timer.WaitForNextTickAsync(ct))
            {
                var page = await ReadPageAsync(workspace, language.Length == 0 ? null : language, ct);
                ct.ThrowIfCancellationRequested();
                if (page.Presentation is null) throw new JsonException();
                _result = page;
                StateHasChanged();
                if (!page.Items.Any(row => row.Capabilities?.Pending == true)) return;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            if (ct.IsCancellationRequested) return;
            await RetryAsync();
        }
        finally
        {
            if (_boardWatch == watch) _boardWatch = null;
        }

        if (!ct.IsCancellationRequested) StateHasChanged();
    }

    private void StopWatchingBoard()
    {
        _boardWatch?.Cancel();
        _boardWatch = null;
    }
}
