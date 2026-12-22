namespace OpenKern.Components.QueriesAndExport.Search.Contracts;

public interface IDocumentSearch
{
    Task<SearchPage> SearchAsync(Guid workspaceId, SearchRequest request,
        CancellationToken ct);

    Task<DocumentMatch> FindNumberAsync(Guid workspaceId, string number, CancellationToken ct);
}