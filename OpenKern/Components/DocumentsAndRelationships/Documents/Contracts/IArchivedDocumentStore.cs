namespace OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;

internal sealed record DocumentErasureTarget(string TypeId, string? Number, long Revision, bool Archived, bool Deleted)
{
    public string? State { get; init; }
}

internal interface IArchivedDocumentStore
{
    Task<DocumentErasureTarget> LockAsync(Guid workspaceId, Guid documentId, CancellationToken ct);

    Task RedactAsync(Guid workspaceId, Guid documentId, string fieldId,
        IReadOnlyList<IReadOnlyList<string>> uniqueRules,
        CancellationToken ct);

    Task DeleteAsync(Guid workspaceId, Guid documentId, DocumentErasureTarget target, CancellationToken ct);
}