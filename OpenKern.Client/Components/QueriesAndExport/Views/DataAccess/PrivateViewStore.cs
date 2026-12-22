using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.JSInterop;
using OpenKern.Client.Components.QueriesAndExport.Views.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;

namespace OpenKern.Client.Components.QueriesAndExport.Views.DataAccess;

internal sealed class PrivateViewStore(IJSRuntime js)
{
    private static string OwnerPath(ActorIdentity actor, Guid workspace) =>
        $"{Uri.EscapeDataString(actor.Issuer)}/{Uri.EscapeDataString(actor.Subject)}/{workspace:D}";

    // Each preset has its own key so saves from two tabs cannot overwrite another preset.
    private static string Prefix(ActorIdentity actor, Guid workspace) =>
        $"openkern.private-views.v1/{OwnerPath(actor, workspace)}/";

    private static string LayoutKey(ActorIdentity actor, Guid workspace, string typeId) =>
        $"openkern.view-layout.v1/{OwnerPath(actor, workspace)}/{Uri.EscapeDataString(typeId)}";

    internal async ValueTask<string?> ReadLayoutAsync(ActorIdentity actor, Guid workspace, string typeId, CancellationToken ct)
    {
        try
        {
            var layout = await js.InvokeAsync<string?>("localStorage.getItem", ct, LayoutKey(actor, workspace, typeId));
            return layout is "board" or "table" ? layout : null;
        }
        catch (JSException)
        {
            return null;
        }
    }

    internal async ValueTask SaveLayoutAsync(ActorIdentity actor, Guid workspace, string typeId, string layout)
    {
        try
        {
            await js.InvokeVoidAsync("localStorage.setItem", LayoutKey(actor, workspace, typeId), layout);
        }
        catch (JSException)
        {
            // The layout link still works when browser storage is blocked or full.
        }
    }

    internal async Task<PrivateView[]> ListAsync(ActorIdentity actor, Guid workspace, CancellationToken ct)
    {
        await using var module = await js.InvokeAsync<IJSObjectReference>("import", ct, "./js/private-views.js");
        var records = await module.InvokeAsync<string[]>("list", ct, Prefix(actor, workspace));
        var views = new List<PrivateView>();
        foreach (var record in records)
            try
            {
                var view = JsonSerializer.Deserialize(record, PrivateViewJson.Default.PrivateView);
                if (view is { Id: var id, Layout: "board" or "table", SortDirection: null or "asc" or "desc" } &&
                    id != Guid.Empty && !string.IsNullOrWhiteSpace(view.Name) &&
                    (!string.IsNullOrEmpty(view.SourceViewId) || !string.IsNullOrEmpty(view.Query?.TypeId)))
                    views.Add(view);
            }
            catch (JsonException)
            {
                /* A damaged entry does not hide other saved views. */
            }

        return views.OrderBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(v => v.Id).ToArray();
    }

    internal ValueTask SaveAsync(ActorIdentity actor, Guid workspace, PrivateView view)
    {
        return js.InvokeVoidAsync("localStorage.setItem", Prefix(actor, workspace) + view.Id.ToString("D"),
            JsonSerializer.Serialize(view, PrivateViewJson.Default.PrivateView));
    }

    internal ValueTask DeleteAsync(ActorIdentity actor, Guid workspace, Guid id)
    {
        return js.InvokeVoidAsync("localStorage.removeItem", Prefix(actor, workspace) + id.ToString("D"));
    }
}

[JsonSerializable(typeof(PrivateView))]
internal partial class PrivateViewJson : JsonSerializerContext;
