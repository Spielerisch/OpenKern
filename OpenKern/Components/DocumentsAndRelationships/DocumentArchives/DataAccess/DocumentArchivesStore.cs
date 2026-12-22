using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenKern.Components.DocumentsAndRelationships.DocumentArchives.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentArchives.Data;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.DocumentsAndRelationships.DocumentArchives.DataAccess;

internal sealed class DocumentArchivesStore(OpenKernDbContext db) : IDocumentArchives
{
    public Task PurgeFieldAsync(Guid workspaceId, string typeId, string fieldId, CancellationToken ct)
    {
        return db.Database.ExecuteSqlInterpolatedAsync($"""
                                                        UPDATE document_archives AS a
                                                        SET fields = a.fields - {fieldId}::text, field_labels = a.field_labels - {fieldId}::text
                                                        FROM documents AS d
                                                        WHERE a.workspace_id = {workspaceId} AND d.workspace_id = a.workspace_id
                                                          AND d.document_id = a.document_id AND d.type_id = {typeId}
                                                          AND (a.fields ? {fieldId} OR a.field_labels ? {fieldId})
                                                        """, ct);
    }

    public void Capture(Guid workspaceId, Guid documentId, long revision, string? state, JsonElement fields,
        DocumentTypeDefinition type)
    {
        db.Add(new DocumentArchive
        {
            WorkspaceId = workspaceId, DocumentId = documentId, Revision = revision, State = state,
            StateLabel = state is null ? null : type.Workflow!.States[state], Fields = fields,
            FieldLabels = JsonSerializer.SerializeToElement(type.Fields.ToDictionary(p => p.Key, p => p.Value.Label))
        });
    }

    public async Task<ArchiveSnapshot> RedactAsync(Guid workspaceId, Guid documentId, long revision, string fieldId,
        CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
                                                       UPDATE document_archives SET fields = fields - {fieldId}::text, field_labels = field_labels - {fieldId}::text
                                                       WHERE workspace_id = {workspaceId} AND document_id = {documentId}
                                                         AND (fields ? {fieldId} OR field_labels ? {fieldId})
                                                       """, ct);
        var snapshot = await GetAsync(workspaceId, documentId, revision, ct);
        // A redaction keeps the state and labels captured at archival, even across a definition migration.
        db.Add(new DocumentArchive
        {
            WorkspaceId = workspaceId, DocumentId = documentId, Revision = revision + 1, State = snapshot.State,
            StateLabel = snapshot.Labels.StateLabel, Fields = snapshot.Fields, FieldLabels = snapshot.Labels.FieldLabels
        });
        return snapshot;
    }

    public Task DeleteAsync(Guid workspaceId, Guid documentId, CancellationToken ct)
    {
        return db.Set<DocumentArchive>().Where(a => a.WorkspaceId == workspaceId && a.DocumentId == documentId)
            .ExecuteDeleteAsync(ct);
    }

    public Task<ArchiveSnapshot> GetAsync(Guid workspaceId, Guid documentId, long revision, CancellationToken ct)
    {
        return db.Read<DocumentArchive>().Where(a =>
                a.WorkspaceId == workspaceId && a.DocumentId == documentId && a.Revision == revision)
            .Select(a => new ArchiveSnapshot(a.State, a.Fields, new ArchiveLabels(a.StateLabel, a.FieldLabels)))
            .SingleAsync(ct);
    }

    public async Task<Dictionary<Guid, ArchiveSnapshot>> LatestAsync(Guid workspaceId, Guid[] documentIds,
        CancellationToken ct)
    {
        var latest = await db.Read<DocumentArchive>()
            .Where(a => a.WorkspaceId == workspaceId && documentIds.Contains(a.DocumentId))
            .GroupBy(a => a.DocumentId).Select(g => g.OrderByDescending(a => a.Revision).First()).ToListAsync(ct);
        return latest.ToDictionary(a => a.DocumentId,
            a => new ArchiveSnapshot(a.State, a.Fields, new ArchiveLabels(a.StateLabel, a.FieldLabels)));
    }

    public Task<Dictionary<long, ArchiveLabels>> GetLabelsAsync(Guid workspaceId, Guid documentId, long[] revisions,
        CancellationToken ct)
    {
        return db.Read<DocumentArchive>().Where(a =>
                a.WorkspaceId == workspaceId && a.DocumentId == documentId && revisions.Contains(a.Revision))
            .Select(a => new { a.Revision, a.StateLabel, a.FieldLabels })
            .ToDictionaryAsync(a => a.Revision, a => new ArchiveLabels(a.StateLabel, a.FieldLabels), ct);
    }
}