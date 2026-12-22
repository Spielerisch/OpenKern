using System.Text.Json;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;

// Apply an ordinary edit within the caller's existing transaction.
internal interface ITransactionalDocumentEdits
{
    // The kernel derives this patch from the stored memberships inside the originating transaction.
    Task<DocumentWriteResult> EditMembershipAsync(Guid workspaceId, Guid documentId, JsonElement fields,
        long? expectedRevision, CancellationToken ct);

    Task<DocumentWriteResult> EditAsync(Guid workspaceId, Guid documentId, JsonElement fields,
        long? expectedRevision, Guid? requestId, CancellationToken ct);
}