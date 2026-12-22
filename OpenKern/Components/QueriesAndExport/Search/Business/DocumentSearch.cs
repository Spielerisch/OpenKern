using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.QueriesAndExport.Search.Contracts;
using OpenKern.Components.QueriesAndExport.Search.DataAccess;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.QueriesAndExport.Search.Business;

internal sealed class DocumentSearch(SerializableWrite transactions) : IDocumentSearch
{
    public Task<SearchPage> SearchAsync(Guid workspaceId, SearchRequest request, CancellationToken ct)
    {
        RequestedLanguage.RequireValid(request.Language);
        if (request.Text.Length == 0 || request.Text.Contains('\0') || request.Scope is not ("active" or "archived" or "both") ||
            request.Offset < 0 || request.Limit is < 1 or > 100)
            throw new WorkspaceProblemException(400, "invalid_search",
                "Supply text, a valid archive scope, a nonnegative offset and a limit of 1–100.");
        return transactions.RunAsync<SearchQueries, SearchPage>(
            (op, token) => op.SearchAsync(workspaceId, request, token), ct);
    }

    public Task<DocumentMatch> FindNumberAsync(Guid workspaceId, string number, CancellationToken ct)
    {
        return transactions.RunAsync<SearchQueries, DocumentMatch>(
            (op, token) => op.NumberAsync(workspaceId, number, token), ct);
    }
}

internal sealed class SearchQueries(IDocumentAccess access, SearchStore store)
{
    public async Task<SearchPage> SearchAsync(Guid workspaceId, SearchRequest request, CancellationToken ct)
    {
        var actor = await access.ForCallerAsync(workspaceId, ct);
        if (!actor.HasWorkspaceAccess)
            throw new WorkspaceProblemException(403, "forbidden", "Workspace access is required.");
        return await store.SearchAsync(workspaceId, actor, request, ct);
    }

    public async Task<DocumentMatch> NumberAsync(Guid workspaceId, string number, CancellationToken ct)
    {
        var actor = await access.ForCallerAsync(workspaceId, ct);
        var row = number.Contains('\0') ? null : await store.NumberAsync(workspaceId, number, ct);
        if (row is null || !actor.CanReadDocument(row.TypeId, row.DocumentId))
            throw new WorkspaceProblemException(404, "document_not_found", "No matching document was found.");
        return row;
    }
}