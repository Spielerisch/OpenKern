using OpenKern.Components.QueriesAndExport.Views.Contracts;

namespace OpenKern.Client.Components.QueriesAndExport.Views.Contracts;

internal interface ISavedViewPages
{
    Task<ViewPage> QueryAsync(Guid workspaceId, DocumentTableQuery query, int offset, int limit,
        string? language, CancellationToken ct, string? text = null);
    Task<ViewPage> ReadAsync(Guid workspaceId, string viewId, int offset, int limit, string? language,
        CancellationToken ct, string? sortDirection, string? text = null);
}

internal static class ViewOptions
{
    internal static string Encode(string? direction, string? text) =>
        (direction is null ? "" : "&sortDirection=" + Uri.EscapeDataString(direction)) +
        (string.IsNullOrEmpty(text) ? "" : "&text=" + Uri.EscapeDataString(text));
}
