using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.ArchivedRecordErasure.Contracts;

public interface IArchivedRecordErasure
{
    Task<DocumentWriteResult> RedactAsync(Guid workspaceId, Guid documentId, string fieldId, long? expectedRevision,
        Guid? requestId, CancellationToken ct);

    Task<DocumentWriteResult> DeleteAsync(Guid workspaceId, Guid documentId, long? expectedRevision,
        Guid? requestId, CancellationToken ct);
}