using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;

namespace OpenKern.Components.QueriesAndExport.Search.Contracts;

internal interface ICollectionSearch
{
    // Compose with the caller's authorized selection inside the same database snapshot.
    IQueryable<Guid>? MatchingIds(Guid workspaceId, DocumentAuthority reader, string? typeId, string? text);
}
