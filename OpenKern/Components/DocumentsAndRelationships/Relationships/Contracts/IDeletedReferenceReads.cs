using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.Relationships.Contracts;

internal interface IDeletedReferenceReads
{
    Task<IReadOnlyDictionary<string, Guid[]>?> DeletedIdsForFieldsAsync(Guid workspaceId, string typeId,
        DocumentAuthority reader, JsonElement fields, CancellationToken ct);

    Task<DocumentView> MarkDocumentAsync(Guid workspaceId, DocumentAuthority reader, DocumentView document,
        CancellationToken ct);

    Task<IReadOnlyList<DocumentView>> MarkPageAsync(Guid workspaceId, string typeId, DocumentAuthority reader,
        IReadOnlyList<DocumentView> documents, CancellationToken ct);

    Task<IReadOnlyList<DocumentRevision>> MarkHistoryAsync(Guid workspaceId, string typeId, DocumentAuthority reader,
        IReadOnlyList<DocumentRevision> revisions, CancellationToken ct);
}