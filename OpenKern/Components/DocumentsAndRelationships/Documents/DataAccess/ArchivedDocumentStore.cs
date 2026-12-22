using Microsoft.EntityFrameworkCore;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Data;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.DataAccess;

internal sealed class ArchivedDocumentStore(OpenKernDbContext db) : IArchivedDocumentStore
{
    public async Task<DocumentErasureTarget> LockAsync(Guid workspaceId, Guid documentId, CancellationToken ct)
    {
        var target = await db.Set<BusinessDocument>().FromSqlInterpolated($"""
                                                                           SELECT * FROM documents WHERE workspace_id = {workspaceId} AND document_id = {documentId} FOR UPDATE
                                                                           """).AsNoTracking().Select(d =>
                new DocumentErasureTarget(d.TypeId, d.Number, d.Revision, d.Archived, false) { State = d.State })
            .SingleOrDefaultAsync(ct);
        if (target is not null) return target;
        // The tombstone supplies the type for checking the caller's grant on a keyed retry after deletion.
        return await db.Read<DeletedDocument>().Where(d => d.WorkspaceId == workspaceId && d.DocumentId == documentId)
                   .Select(d => new DocumentErasureTarget(d.TypeId, d.Number, 0, false, true)).SingleOrDefaultAsync(ct)
               ?? throw new WorkspaceProblemException(404, "document_not_found", "The document was not found.");
    }

    public async Task RedactAsync(Guid workspaceId, Guid documentId, string fieldId,
        IReadOnlyList<IReadOnlyList<string>> uniqueRules, CancellationToken ct)
    {
        var released = uniqueRules.Select((fields, index) => (fields, index))
            .Where(rule => rule.fields.Contains(fieldId, StringComparer.Ordinal)).Select(rule => rule.index).ToArray();
        if (released.Length > 0)
            await db.Set<UniqueValue>().Where(v => v.WorkspaceId == workspaceId && v.DocumentId == documentId &&
                                                   released.Contains(v.Rule)).ExecuteDeleteAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
                                                       UPDATE documents SET fields = fields - {fieldId}::text, revision = revision + 1, write_fence = write_fence + 1
                                                       WHERE workspace_id = {workspaceId} AND document_id = {documentId}
                                                       """, ct);
    }

    public async Task DeleteAsync(Guid workspaceId, Guid documentId, DocumentErasureTarget target, CancellationToken ct)
    {
        await db.Set<UniqueValue>().Where(v => v.WorkspaceId == workspaceId && v.DocumentId == documentId)
            .ExecuteDeleteAsync(ct);
        await db.Set<BusinessDocument>().Where(d => d.WorkspaceId == workspaceId && d.DocumentId == documentId)
            .ExecuteDeleteAsync(ct);
        db.Add(new DeletedDocument
            { WorkspaceId = workspaceId, DocumentId = documentId, TypeId = target.TypeId, Number = target.Number });
    }
}