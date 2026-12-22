using OpenKern.Components.QueriesAndExport.Views.Contracts;

namespace OpenKern.Client.Components.QueriesAndExport.Views.Contracts;

public sealed record PrivateView(Guid Id, string Name, string SourceViewId, string Layout, string? SortDirection)
{
    public DocumentTableQuery? Query { get; init; }
}
