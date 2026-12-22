using System.Text.Json;
using OpenKern.Components.DocumentsAndRelationships.DocumentHistory.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.Business;

internal sealed class DocumentOperations(SerializableWrite writes) : IDocuments
{
    private static readonly JsonElement EmptyFields =
        JsonSerializer.SerializeToElement(new Dictionary<string, string>());

    public Task<DocumentTypeEntry[]> TypesAsync(Guid workspaceId, string? language, CancellationToken ct)
    {
        return writes.RunAsync<DocumentBrowsing, DocumentTypeEntry[]>(
            (query, token) => query.TypesAsync(workspaceId, language, token), ct);
    }

    public Task<ArchivePage> ArchivePageAsync(Guid workspaceId, string? typeId, int offset, int limit, string? language,
        CancellationToken ct, string? text = null)
    {
        return writes.RunAsync<DocumentBrowsing, ArchivePage>(
            (query, token) => query.ArchivePageAsync(workspaceId, typeId, offset, limit, language, token, text), ct);
    }

    public Task<DocumentRestoreForm> RestoreFormAsync(Guid workspaceId, Guid documentId, string? state,
        string? language, CancellationToken ct)
    {
        return writes.RunAsync<DocumentQueries, DocumentRestoreForm>(
            (query, token) => query.RestoreFormAsync(workspaceId, documentId, state, language, token), ct);
    }

    public Task<DocumentCollection> ListAsync(Guid workspaceId, string typeId, string[] states, int offset, int limit,
        string? language, CancellationToken ct, string? text = null, string? referenceText = null)
    {
        return writes.RunAsync<DocumentBrowsing, DocumentCollection>(
            (query, token) => query.ListAsync(workspaceId, typeId, states, offset, limit, language, token, text, referenceText), ct);
    }

    public Task<DocumentCreateForm> CreateFormAsync(Guid workspaceId, CreateDocument proposed, string? language,
        CancellationToken ct)
    {
        return writes.RunAsync<DocumentBrowsing, DocumentCreateForm>(
            (query, token) => query.CreateFormAsync(workspaceId, proposed, language, token), ct);
    }

    public Task<DocumentWriteResult> CreateAsync(Guid workspaceId, string typeId, JsonElement fields,
        Guid? requestId, CancellationToken ct)
    {
        return writes.RunAsync<DocumentWriter, DocumentWriteResult>(
            (writer, token) => writer.CreateAsync(workspaceId, typeId, fields, requestId, token), ct);
    }

    public Task<DocumentWriteResult> EditAsync(Guid workspaceId, Guid documentId, JsonElement fields,
        long? expectedRevision, Guid? requestId, CancellationToken ct)
    {
        return writes.RunAsync<ITransactionalDocumentEdits, DocumentWriteResult>(
            (writer, token) => writer.EditAsync(workspaceId, documentId, fields, expectedRevision, requestId, token),
            ct);
    }

    public Task<DocumentWriteResult> TransitionAsync(Guid workspaceId, Guid documentId, string transition,
        JsonElement fields,
        long? expectedRevision, Guid? requestId, CancellationToken ct)
    {
        return writes.RunAsync<DocumentWriter, DocumentWriteResult>(
            (writer, token) => writer.ChangeAsync(workspaceId, documentId, transition, fields, expectedRevision,
                requestId, token), ct);
    }

    public Task<DocumentView> ReadAsync(Guid workspaceId, Guid documentId, CancellationToken ct)
    {
        return ReadAsync(workspaceId, documentId, null, ct);
    }

    public Task<DocumentView> ReadAsync(Guid workspaceId, Guid documentId, string? language, CancellationToken ct)
    {
        return writes.RunAsync<DocumentQueries, DocumentView>(
            (reads, token) => reads.ReadLocalizedAsync(workspaceId, documentId, language, token), ct);
    }

    public Task<DocumentWriteResult> ArchiveAsync(Guid workspaceId, Guid documentId, long? expectedRevision,
        Guid? requestId, CancellationToken ct)
    {
        return writes.RunAsync<DocumentArchiveWriter, DocumentWriteResult>((writer, token) =>
            writer.SetArchivedAsync(workspaceId, documentId, true, null, EmptyFields, expectedRevision, requestId,
                token), ct);
    }

    public Task<DocumentWriteResult> RestoreAsync(Guid workspaceId, Guid documentId, string? state, JsonElement fields,
        long? expectedRevision, Guid? requestId, CancellationToken ct)
    {
        return writes.RunAsync<DocumentArchiveWriter, DocumentWriteResult>((writer, token) =>
                writer.SetArchivedAsync(workspaceId, documentId, false, state, fields, expectedRevision, requestId,
                    token),
            ct);
    }

    public Task<IReadOnlyList<DocumentRevision>> HistoryAsync(Guid workspaceId, Guid documentId, CancellationToken ct)
    {
        return ReadRevisionsAsync(workspaceId, documentId, null, ct);
    }

    public Task<DocumentHistoryPage> HistoryPageAsync(Guid workspaceId, Guid documentId, long? before, int limit,
        long? revision, string? language, CancellationToken ct)
    {
        return writes.RunAsync<DocumentQueries, DocumentHistoryPage>((reads, token) =>
            reads.HistoryPageAsync(workspaceId, documentId, before, limit, revision, language, token), ct);
    }

    public async Task<DocumentRevision> RevisionAsync(Guid workspaceId, Guid documentId, long revision,
        CancellationToken ct)
    {
        return (await ReadRevisionsAsync(workspaceId, documentId, revision, ct)).Single();
    }

    // Read the current grants, document, and any archived metadata from the same snapshot.
    private Task<IReadOnlyList<DocumentRevision>> ReadRevisionsAsync(Guid workspaceId, Guid documentId, long? revision,
        CancellationToken ct)
    {
        return writes.RunAsync<DocumentQueries, IReadOnlyList<DocumentRevision>>((reads, token) =>
            reads.HistoryAsync(workspaceId, documentId, revision, token), ct);
    }
}
