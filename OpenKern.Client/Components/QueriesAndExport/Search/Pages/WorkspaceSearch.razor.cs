using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using OpenKern.Client.Components.DocumentsAndRelationships.Documents.DataAccess;
using OpenKern.Client.Components.QueriesAndExport.Search.DataAccess;
using OpenKern.Client.Configuration;
using OpenKern.Client.Layout;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.QueriesAndExport.Search.Contracts;

namespace OpenKern.Client.Components.QueriesAndExport.Search.Pages;

public partial class WorkspaceSearch
{
    [Parameter] public Guid WorkspaceId { get; set; }
    [Parameter] public string? Query { get; set; }
    [Parameter] public string? TypeId { get; set; }
    [Parameter] public string? Scope { get; set; }
    [Parameter] public string? PageNumber { get; set; }
    [Parameter] public string? Selection { get; set; }
    [CascadingParameter] private WorkspaceLayout Shell { get; set; } = null!;
    [Inject] private WorkspaceSearchClient Search { get; set; } = null!;
    [Inject] private DocumentWorkspaceClient Documents { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;

    private string EffectiveScope => Scope is "both" or "archived" ? Scope : "active";
    private int Page => int.TryParse(PageNumber, out var page) && page > 0 && page <= int.MaxValue / WorkspaceSearchClient.PageSize ? page : 1;
    private Guid? Selected => Guid.TryParse(Selection, out var id) ? id : null;
    private string _draft = "";
    private SearchPage? _results;
    private DocumentView? _preview;
    private string? _error;
    private CancellationTokenSource? _pending;
    private (Guid Workspace, string? Query, string? Type, string Scope, int Page, Guid? Selected)? _loaded;
    private Guid? _lastSelection;
    private bool _focusResults, _focusPreview;
    private ElementReference _resultsHeading, _previewHeading;

    private string TypeLabel(string id) => Shell.Types.FirstOrDefault(type => type.TypeId == id)?.Label ?? id;

    private string Url(string? query, string? type, string scope, int page, Guid? selected = null) =>
        Navigation.GetUriWithQueryParameters(Navigation.ToAbsoluteUri($"workspaces/{WorkspaceId:D}").AbsoluteUri,
            new Dictionary<string, object?>
            {
                ["section"] = "search", ["q"] = string.IsNullOrEmpty(query) ? null : query,
                ["type"] = string.IsNullOrEmpty(type) ? null : type, ["scope"] = scope == "active" ? null : scope,
                ["page"] = page == 1 ? null : page, ["selected"] = selected
            });

    private string RecordUrl(Guid id)
    {
        var source = new Uri(Url(Query, TypeId, EffectiveScope, Page, id)).Query;
        return $"workspaces/{WorkspaceId:D}/records/{id:D}?source={Uri.EscapeDataString(source)}";
    }

    private Task SubmitAsync() => NavigateAsync(TypeId, EffectiveScope);
    private Task ChangeTypeAsync(ChangeEventArgs args) => NavigateAsync(args.Value?.ToString(), EffectiveScope);
    private Task ChangeScopeAsync(ChangeEventArgs args) => NavigateAsync(TypeId, args.Value?.ToString() ?? "active");

    private Task NavigateAsync(string? type, string scope)
    {
        var url = Url(_draft, type, scope, 1);
        if (url == Navigation.Uri) return LoadAsync();
        Navigation.NavigateTo(url);
        return Task.CompletedTask;
    }

    protected override Task OnParametersSetAsync()
    {
        var current = (WorkspaceId, Query, TypeId, EffectiveScope, Page, Selected);
        if (_loaded == current) return Task.CompletedTask;
        _loaded = current;
        _draft = Query ?? "";
        _focusPreview = Selected.HasValue;
        _focusResults = _lastSelection.HasValue && !Selected.HasValue;
        _lastSelection = Selected;
        return LoadAsync();
    }

    private async Task LoadAsync()
    {
        _pending?.Cancel();
        _results = null;
        _preview = null;
        _error = null;
        if (string.IsNullOrEmpty(Query)) return;
        using var request = new CancellationTokenSource();
        _pending = request;
        var ct = request.Token;
        try
        {
            // A record can disappear between the search and the separately authorized preview read.
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var results = await Search.FindAsync(WorkspaceId, Query, TypeId, EffectiveScope, Page, ct);
                ct.ThrowIfCancellationRequested();
                if (Page > 1 && results.Items.Count == 0)
                {
                    var last = (int)Math.Clamp((results.Total - 1) / WorkspaceSearchClient.PageSize + 1, 1, Page - 1);
                    Navigation.NavigateTo(Url(Query, TypeId, EffectiveScope, last), replace: true);
                    return;
                }
                var hit = results.Items.FirstOrDefault(item => item.DocumentId == Selected) ?? results.Items.FirstOrDefault();
                _results = results;
                if (hit is not null)
                {
                    StateHasChanged();
                    try
                    {
                        var preview = await Documents.OpenAsync(WorkspaceId, hit.DocumentId, ct);
                        ct.ThrowIfCancellationRequested();
                        if (preview.Revision != hit.Revision && attempt == 0) continue;
                        _preview = preview;
                    }
                    catch (HttpRequestException ex) when (attempt == 0 && ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
                    {
                        continue;
                    }
                }
                break;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            if (!ct.IsCancellationRequested) _error = "Couldn’t load search results.";
        }
        finally
        {
            if (_pending == request) _pending = null;
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusPreview && _preview is not null)
        {
            _focusPreview = false;
            await _previewHeading.FocusAsync(true);
        }
        if (_focusResults && _results is not null)
        {
            _focusResults = false;
            await _resultsHeading.FocusAsync(true);
        }
    }

    private static string PreviewValue(DocumentView record, JsonProperty field)
    {
        string Format(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var id))
            {
                if (record.DeletedReferenceIds?.GetValueOrDefault(field.Name)?.Contains(id) == true) return UiText.Get("Deleted");
                if (record.RestrictedReferences?.GetValueOrDefault(field.Name)?.Contains(id) == true) return UiText.Get("Restricted");
                if (record.ReferenceLabels?.TryGetValue(id, out var label) == true &&
                    (record.ArchivedReferenceFields?.Contains(field.Name) == true ||
                     record.FieldSchema?.Any(f => f.FieldId == field.Name && f.TargetType is not null) == true)) return label;
            }
            return value.ValueKind switch
            {
                JsonValueKind.True => UiText.Get("Yes"), JsonValueKind.False => UiText.Get("No"),
                JsonValueKind.Null => UiText.Get("Not set"), _ => value.ToString()
            };
        }

        return field.Value.ValueKind == JsonValueKind.Array
            ? string.Join(", ", field.Value.EnumerateArray().Select(Format)) : Format(field.Value);
    }

    public void Dispose() => _pending?.Cancel();
}
