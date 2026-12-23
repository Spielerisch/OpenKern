using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;

namespace OpenKern.Components.QueriesAndExport.Views.Contracts;

internal sealed record ViewQueryResult(ViewPage Page, IReadOnlyList<string> ExportColumns);

internal sealed record ViewExportLine(IReadOnlyList<string> Columns, DocumentView? Row);

internal interface IViewExportRows
{
    IAsyncEnumerable<ViewExportLine> StreamAsync(Guid workspaceId, string viewId, string scope, CancellationToken ct, string? text,
        string? sortDirection);
}

public interface ISharedViews : IWorkspaceDirectory
{
    Task<ViewPage> TableAsync(Guid workspaceId, DocumentTableQuery table, int offset, int limit, string? language, CancellationToken ct, string? text = null);
    Task<ViewPage> RunAsync(Guid workspaceId, SharedViewRequest request, CancellationToken ct);
    Task<ViewPage> RunAsync(Guid workspaceId, string viewId, string scope, int offset, int limit, CancellationToken ct);

    Task<ViewPage> RunAsync(Guid workspaceId, string viewId, string scope, int offset, int limit, CancellationToken ct,
        string? language);
}