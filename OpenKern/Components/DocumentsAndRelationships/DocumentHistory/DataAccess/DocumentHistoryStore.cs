using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentArchives.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentHistory.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentHistory.Data;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.DocumentsAndRelationships.DocumentHistory.DataAccess;

internal sealed class DocumentHistoryStore(OpenKernDbContext db, IDocumentArchives archives) : IDocumentHistory
{
    public Task PurgeFieldAsync(Guid workspaceId, string typeId, string fieldId, CancellationToken ct)
    {
        return db.Database.ExecuteSqlInterpolatedAsync($"""
                                                        UPDATE document_history AS h
                                                        SET fields = h.fields - {fieldId}::text, changes = h.changes - {fieldId}::text,
                                                            has_erased_changes = h.has_erased_changes OR (h.changes ? {fieldId})
                                                        FROM documents AS d
                                                        WHERE h.workspace_id = {workspaceId} AND d.workspace_id = h.workspace_id
                                                          AND d.document_id = h.document_id AND d.type_id = {typeId}
                                                          AND (h.fields ? {fieldId} OR h.changes ? {fieldId})
                                                        """, ct);
    }

    public void Append(Guid workspaceId, DocumentView document, JsonElement previousFields, string action,
        string? transaction, string? fromState, ActorIdentity actor)
    {
        var changes = new Dictionary<string, FieldChange>();
        var names = previousFields.EnumerateObject().Select(p => p.Name)
            .Union(document.Fields.EnumerateObject().Select(p => p.Name), StringComparer.Ordinal);
        foreach (var name in names)
        {
            JsonElement? oldValue = previousFields.TryGetProperty(name, out var prior) ? prior : null;
            JsonElement? newValue = document.Fields.TryGetProperty(name, out var next) ? next : null;
            if (oldValue is { } left && newValue is { } right && JsonElement.DeepEquals(left, right)) continue;
            changes.Add(name, new FieldChange(oldValue, newValue));
        }

        db.Add(new DocumentHistoryEntry
        {
            WorkspaceId = workspaceId, DocumentId = document.DocumentId, Revision = document.Revision,
            ActorIssuer = actor.Issuer, ActorSubject = actor.Subject, At = DateTimeOffset.UtcNow,
            Action = action, FromState = fromState, ToState = document.State, TransactionId = transaction,
            Fields = document.Fields, Changes = JsonSerializer.SerializeToElement(changes, JsonSerializerOptions.Web)
        });
    }

    public Task RedactAsync(Guid workspaceId, Guid documentId, string fieldId, CancellationToken ct)
    {
        return db.Database.ExecuteSqlInterpolatedAsync($"""
                                                        UPDATE document_history SET fields = fields - {fieldId}::text, changes = changes - {fieldId}::text,
                                                            has_erased_changes = has_erased_changes OR (changes ? {fieldId})
                                                        WHERE workspace_id = {workspaceId} AND document_id = {documentId}
                                                          AND (fields ? {fieldId} OR changes ? {fieldId})
                                                        """, ct);
    }

    public Task DeleteAsync(Guid workspaceId, Guid documentId, CancellationToken ct)
    {
        return db.Set<DocumentHistoryEntry>().Where(h => h.WorkspaceId == workspaceId && h.DocumentId == documentId)
            .ExecuteDeleteAsync(ct);
    }

    public async Task<IReadOnlyList<DocumentRevision>> ReadAsync(Guid workspaceId, DocumentView document,
        DocumentAuthority reader, long? revision, CancellationToken ct)
    {
        var query = db.Read<DocumentHistoryEntry>()
            .Where(h => h.WorkspaceId == workspaceId && h.DocumentId == document.DocumentId);
        if (revision.HasValue) query = query.Where(h => h.Revision == revision.Value);
        var entries = await query.OrderBy(h => h.Revision).ToListAsync(ct);
        return await ProjectAsync(workspaceId, document, reader, entries, revision.HasValue, ct);
    }

    public async Task<IReadOnlyList<DocumentRevision>> ReadBeforeAsync(Guid workspaceId, DocumentView document,
        DocumentAuthority reader, long? before, int take, CancellationToken ct)
    {
        var source = db.Read<DocumentHistoryEntry>()
            .Where(h => h.WorkspaceId == workspaceId && h.DocumentId == document.DocumentId);
        var visible = new List<DocumentRevision>(take);
        var batchSize = Math.Max(25, take);
        while (visible.Count < take)
        {
            var query = before is { } cursor ? source.Where(h => h.Revision < cursor) : source;
            var batch = await query.OrderByDescending(h => h.Revision).Take(batchSize).ToListAsync(ct);
            visible.AddRange(
                (await ProjectAsync(workspaceId, document, reader, batch, false, ct)).Take(take - visible.Count));
            if (batch.Count < batchSize) break;
            before = batch[^1].Revision;
        }

        return visible;
    }

    private async Task<IReadOnlyList<DocumentRevision>> ProjectAsync(Guid workspaceId, DocumentView document,
        DocumentAuthority reader, List<DocumentHistoryEntry> entries, bool exact, CancellationToken ct)
    {
        var archiveRevisions = entries.Where(e => e.Action is "archive" or "redact").Select(e => e.Revision).ToArray();
        var labels = archiveRevisions.Length == 0
            ? []
            : await archives.GetLabelsAsync(workspaceId, document.DocumentId, archiveRevisions, ct);
        var results = new List<DocumentRevision>(entries.Count);
        foreach (var entry in entries)
        {
            var fields = reader.ProjectFields(document.TypeId, entry.Fields, true);
            var changes = new Dictionary<string, FieldChange>();
            foreach (var property in entry.Changes.EnumerateObject())
            {
                if (!reader.CanSeeHistoricalField(document.TypeId, property.Name)) continue;
                var change = property.Value.Deserialize<FieldChange>(JsonSerializerOptions.Web)!;
                var oldValue = change.OldValue;
                var newValue = change.NewValue;
                if (oldValue is { } previous)
                {
                    if (reader.TryProjectValue(document.TypeId, property.Name, previous, out var projected, true))
                        oldValue = projected;
                    else if (previous.ValueKind == JsonValueKind.Array) oldValue = null;
                    else continue;
                }

                if (newValue is { } next)
                {
                    if (reader.TryProjectValue(document.TypeId, property.Name, next, out var projected, true))
                        newValue = projected;
                    else if (next.ValueKind == JsonValueKind.Array) newValue = null;
                    else continue;
                }

                if (oldValue is null && newValue is null) continue;
                if (oldValue is { } left && newValue is { } right && JsonElement.DeepEquals(left, right)) continue;
                changes.Add(property.Name, new FieldChange(oldValue, newValue));
            }

            if (!exact && entry.Action == "edit" && changes.Count == 0
                && (entry.HasErasedChanges || entry.Changes.EnumerateObject().Any()))
                continue;
            var captured = entry.Action is "archive" or "redact" ? labels[entry.Revision] : null;
            results.Add(new DocumentRevision(document.DocumentId, document.TypeId, document.Number, entry.Revision,
                entry.Action, entry.TransactionId, entry.FromState, entry.ToState, entry.ActorIssuer,
                entry.ActorSubject,
                entry.At, JsonSerializer.SerializeToElement(fields), changes)
            {
                StateLabel = captured?.StateLabel,
                FieldLabels = captured?.VisibleFields(document.TypeId, entry.Fields, reader)
            });
        }

        return results;
    }
}
