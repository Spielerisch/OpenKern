using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.DocumentHistory.Contracts;

internal interface IDocumentHistory
{
    Task PurgeFieldAsync(Guid workspaceId, string typeId, string fieldId, CancellationToken ct);
    Task RedactAsync(Guid workspaceId, Guid documentId, string fieldId, CancellationToken ct);
    Task DeleteAsync(Guid workspaceId, Guid documentId, CancellationToken ct);

    void Append(Guid workspaceId, DocumentView document, JsonElement previousFields, string action,
        string? transaction, string? fromState, ActorIdentity actor);

    Task<IReadOnlyList<DocumentRevision>> ReadAsync(Guid workspaceId, DocumentView document,
        DocumentAuthority reader, long? revision, CancellationToken ct);

    Task<IReadOnlyList<DocumentRevision>> ReadBeforeAsync(Guid workspaceId, DocumentView document,
        DocumentAuthority reader, long? before, int take, CancellationToken ct);
}