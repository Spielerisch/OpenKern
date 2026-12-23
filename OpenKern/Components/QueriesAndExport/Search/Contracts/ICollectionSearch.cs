using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Data;

namespace OpenKern.Components.QueriesAndExport.Search.Contracts;

internal interface ICollectionSearch
{
    // Compose with the caller's authorized selection inside the same database snapshot.
    IQueryable<Guid>? MatchingIds(Guid workspaceId, DocumentAuthority reader, string? typeId, string? text);
    IQueryable<Guid>? MatchingIds(IQueryable<BusinessDocument> candidates, DocumentAuthority reader, string? typeId,
        string? text);
}
