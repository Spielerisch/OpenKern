using System.Text.Json;
using OpenKern.Components.DocumentsAndRelationships.DocumentHistory.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;

public interface IDocuments
{
    Task<DocumentTypeEntry[]> TypesAsync(Guid workspaceId, string? language, CancellationToken ct);

    Task<ArchivePage> ArchivePageAsync(Guid workspaceId, string? typeId, int offset, int limit, string? language,
        CancellationToken ct, string? text = null);

    Task<DocumentRestoreForm> RestoreFormAsync(Guid workspaceId, Guid documentId, string? state, string? language,
        CancellationToken ct);

    Task<DocumentCollection> ListAsync(Guid workspaceId, string typeId, string[] states, int offset, int limit,
        string? language, CancellationToken ct, string? text = null, string? referenceText = null);

    Task<DocumentCreateForm> CreateFormAsync(Guid workspaceId, CreateDocument proposed, string? language,
        CancellationToken ct);

    Task<DocumentWriteResult> CreateAsync(Guid workspaceId, string typeId, JsonElement fields,
        Guid? requestId, CancellationToken ct);

    Task<DocumentWriteResult> EditAsync(Guid workspaceId, Guid documentId, JsonElement fields,
        long? expectedRevision, Guid? requestId, CancellationToken ct);

    Task<DocumentWriteResult> TransitionAsync(Guid workspaceId, Guid documentId, string transition, JsonElement fields,
        long? expectedRevision, Guid? requestId, CancellationToken ct);

    Task<DocumentWriteResult> ArchiveAsync(Guid workspaceId, Guid documentId, long? expectedRevision,
        Guid? requestId, CancellationToken ct);

    Task<DocumentWriteResult> RestoreAsync(Guid workspaceId, Guid documentId, string? state, JsonElement fields,
        long? expectedRevision, Guid? requestId, CancellationToken ct);

    Task<DocumentView> ReadAsync(Guid workspaceId, Guid documentId, CancellationToken ct);
    Task<DocumentView> ReadAsync(Guid workspaceId, Guid documentId, string? language, CancellationToken ct);
    Task<IReadOnlyList<DocumentRevision>> HistoryAsync(Guid workspaceId, Guid documentId, CancellationToken ct);

    Task<DocumentHistoryPage> HistoryPageAsync(Guid workspaceId, Guid documentId, long? before, int limit,
        long? revision, string? language, CancellationToken ct);

    Task<DocumentRevision> RevisionAsync(Guid workspaceId, Guid documentId, long revision, CancellationToken ct);
}
