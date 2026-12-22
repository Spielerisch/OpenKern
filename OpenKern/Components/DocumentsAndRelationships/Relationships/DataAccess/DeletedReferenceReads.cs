using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Data;
using OpenKern.Components.DocumentsAndRelationships.RelationshipRules.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Relationships.Contracts;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.DocumentsAndRelationships.Relationships.DataAccess;

internal sealed class DeletedReferenceReads(OpenKernDbContext db) : IDeletedReferenceReads
{
    public async Task<IReadOnlyDictionary<string, Guid[]>?> DeletedIdsForFieldsAsync(Guid workspaceId, string typeId,
        DocumentAuthority reader, JsonElement fields, CancellationToken ct)
    {
        return MarkFields(fields, await FindAsync(workspaceId, typeId, reader, Values(fields), ct));
    }

    public async Task<DocumentView> MarkDocumentAsync(Guid workspaceId, DocumentAuthority reader, DocumentView document,
        CancellationToken ct)
    {
        var deleted = await FindAsync(workspaceId, document.TypeId, reader, Values(document.Fields), ct);
        return MarkDocument(document, reader, deleted);
    }

    public async Task<IReadOnlyList<DocumentRevision>> MarkHistoryAsync(Guid workspaceId, string typeId,
        DocumentAuthority reader,
        IReadOnlyList<DocumentRevision> revisions, CancellationToken ct)
    {
        var deleted = await FindAsync(workspaceId, typeId, reader, revisions.SelectMany(Values), ct);
        return revisions.Select(revision =>
        {
            var marked = MarkFields(revision.Fields, deleted);
            return revision with
            {
                DeletedReferences = marked?.Keys.ToArray(), DeletedReferenceIds = marked,
                RestrictedReferences = reader.RestrictedReferences(typeId, revision.Fields),
                Changes = revision.Changes.ToDictionary(c => c.Key, c =>
                {
                    var old = DeletedIds(c.Key, c.Value.OldValue, deleted);
                    var next = DeletedIds(c.Key, c.Value.NewValue, deleted);
                    return c.Value with
                    {
                        OldTargetDeleted = old is not null, NewTargetDeleted = next is not null,
                        OldDeletedIds = old, NewDeletedIds = next,
                        OldRestrictedIds = reader.RestrictedReferenceIds(typeId, c.Key, c.Value.OldValue),
                        NewRestrictedIds = reader.RestrictedReferenceIds(typeId, c.Key, c.Value.NewValue)
                    };
                })
            };
        }).ToArray();
    }

    public async Task<IReadOnlyList<DocumentView>> MarkPageAsync(Guid workspaceId, string typeId,
        DocumentAuthority reader,
        IReadOnlyList<DocumentView> documents, CancellationToken ct)
    {
        var deleted = await FindAsync(workspaceId, typeId, reader, documents.SelectMany(VisibleValues), ct);
        return documents.Select(d => MarkDocument(d, reader.ForState(d.State), deleted)).ToArray();
    }

    // The caller supplies only fields and deltas already projected under current field and target grants.
    // Resolve all visible IDs for a history read together, including IDs that occur only on the old side of a change.
    private async Task<HashSet<(string Field, Guid Id)>> FindAsync(Guid workspaceId, string typeId,
        DocumentAuthority reader,
        IEnumerable<(string Field, JsonElement? Value)> visible, CancellationToken ct)
    {
        var references = new HashSet<(string Field, string Type, Guid Id)>();
        foreach (var (field, value) in visible)
            if (reader.VisibleReferenceTargetType(typeId, field) is { } targetType)
                foreach (var id in ReferenceIds.Read(value))
                    if (reader.CanReadDocument(targetType, id))
                        references.Add((field, targetType, id));
        if (references.Count == 0) return [];

        var ids = references.Select(link => link.Id).Distinct().ToArray();
        var tombstones = await db.Read<DeletedDocument>()
            .Where(d => d.WorkspaceId == workspaceId && ids.Contains(d.DocumentId))
            .Select(d => new { d.DocumentId, d.TypeId }).ToDictionaryAsync(d => d.DocumentId, d => d.TypeId, ct);
        return references.Where(link => tombstones.GetValueOrDefault(link.Id) == link.Type)
            .Select(link => (link.Field, link.Id)).ToHashSet();
    }

    private static IEnumerable<(string Field, JsonElement? Value)> Values(JsonElement snapshot)
    {
        return snapshot.EnumerateObject().Select(field => (field.Name, (JsonElement?)field.Value));
    }

    private static IEnumerable<(string Field, JsonElement? Value)> VisibleValues(DocumentView document)
    {
        return Values(document.Fields)
            .Concat(document.CardFields?.Select(pair => (pair.Key, (JsonElement?)pair.Value)) ?? []);
    }

    private static IEnumerable<(string Field, JsonElement? Value)> Values(DocumentRevision revision)
    {
        return Values(revision.Fields)
            .Concat(revision.Changes.SelectMany(c => new[] { (c.Key, c.Value.OldValue), (c.Key, c.Value.NewValue) }));
    }

    private static Guid[]? DeletedIds(string field, JsonElement? value, HashSet<(string Field, Guid Id)> deleted)
    {
        if (deleted.Count == 0) return null;
        var ids = ReferenceIds.Read(value).Where(id => deleted.Contains((field, id))).ToArray();
        return ids.Length > 0 ? ids : null;
    }

    private static Dictionary<string, Guid[]>? MarkFields(JsonElement fields, HashSet<(string Field, Guid Id)> deleted)
    {
        if (deleted.Count == 0) return null;
        var marked = new Dictionary<string, Guid[]>();
        foreach (var field in fields.EnumerateObject())
            if (DeletedIds(field.Name, field.Value, deleted) is { } ids)
                marked[field.Name] = ids;
        return marked.Count > 0 ? marked : null;
    }

    private static DocumentView MarkDocument(DocumentView document, DocumentAuthority reader,
        HashSet<(string Field, Guid Id)> deleted)
    {
        var marked = MarkFields(document.Fields, deleted);
        if (document.CardFields is not null && deleted.Count != 0)
            foreach (var (field, value) in document.CardFields)
                if (DeletedIds(field, value, deleted) is { } ids)
                    (marked ??= [])[field] = ids;
        return document with
        {
            DeletedReferences = marked?.Keys.ToArray(), DeletedReferenceIds = marked,
            RestrictedReferences = reader.RestrictedReferences(document.TypeId, document.Fields)
        };
    }
}