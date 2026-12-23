using System.Runtime.CompilerServices;
using System.Text.Json;
using OpenKern.Components.DocumentsAndRelationships.DocumentValidation.Contracts;
using Microsoft.EntityFrameworkCore;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentHistory.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Business;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Data;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.DataAccess;

internal sealed class MigrationDocumentStore(OpenKernDbContext db, IDocumentHistory history) : IMigrationDocumentStore
{
    public async IAsyncEnumerable<ArchivedDocumentState> ArchivedStatesAsync(Guid workspaceId, string[] typeIds,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var archives = db.Read<BusinessDocument>()
            .Where(d => d.WorkspaceId == workspaceId && d.Archived && typeIds.Contains(d.TypeId))
            .Select(d => new ArchivedDocumentState(d.DocumentId, d.TypeId, d.State));
        await foreach (var archive in archives.AsAsyncEnumerable().WithCancellation(ct))
            yield return archive;
    }

    public async IAsyncEnumerable<DocumentForMigration> ReadAsync(Guid workspaceId, WorkspaceDefinition live,
        WorkspaceDefinition candidate,
        IReadOnlyList<FieldBackfill> backfills,
        [EnumeratorCancellation] CancellationToken ct)
    {
        // Unchanged keys need a fresh duplicate check if a backfill can supply one of their components.
        var byType = backfills.ToLookup(b => b.TypeId);
        var newRules = candidate.DocumentTypes.ToDictionary(type => type.Key, type =>
        {
            var previous = live.DocumentTypes.GetValueOrDefault(type.Key);
            var includesPreviouslyExemptArchives = previous?.UniqueActiveOnly == true && !type.Value.UniqueActiveOnly;
            return type.Value.Unique.Select((fields, index) => (fields, index))
                .Where(rule => includesPreviouslyExemptArchives || byType[type.Key].Any(b => rule.fields.Contains(b.FieldId)) ||
                               previous?.Unique.Any(old => old.SequenceEqual(rule.fields, StringComparer.Ordinal)) !=
                               true).ToArray();
        });
        var archiveReservationTypes = candidate.DocumentTypes.Where(type =>
            !type.Value.UniqueActiveOnly && newRules[type.Key].Length > 0).Select(type => type.Key).ToArray();
        var docs = db.Read<BusinessDocument>().Where(d => d.WorkspaceId == workspaceId &&
                                                          (!d.Archived || archiveReservationTypes.Contains(d.TypeId)))
            .OrderBy(d => d.DocumentId).Select(d => new { d.DocumentId, d.TypeId, d.State, d.Archived, d.Fields });
        await foreach (var doc in docs.AsAsyncEnumerable().WithCancellation(ct))
        {
            var fills = doc.Archived ? [] : MissingFields(candidate.DocumentTypes[doc.TypeId], doc.Fields, byType[doc.TypeId]);
            var projected = Fill(doc.Fields, fills);
            var keys = new List<UniqueRuleKey>();
            if (newRules.TryGetValue(doc.TypeId, out var rules))
                foreach (var (fields, index) in rules)
                    if (DocumentRepository.Digest(fields, projected) is { } digest)
                        keys.Add(new UniqueRuleKey(index, Convert.ToHexString(digest)));
            yield return new DocumentForMigration(doc.DocumentId, doc.TypeId, doc.State, doc.Archived, projected,
                keys) { OriginalFields = doc.Fields, Fills = fills };
        }
    }

    public async Task ApplyAsync(Guid workspaceId, WorkspaceDefinition live, WorkspaceDefinition candidate,
        IReadOnlyList<StateMapping> mappings, IReadOnlyList<FieldBackfill> backfills, ActorIdentity actor,
        CancellationToken ct)
    {
        // Select all sources first. A destination can itself be another mapping's source.
        var stateRules = mappings.ToLookup(m => m.TypeId);
        var fieldRules = backfills.ToLookup(b => b.TypeId);
        foreach (var typeId in stateRules.Select(g => g.Key).Union(fieldRules.Select(g => g.Key)).Order(StringComparer.Ordinal))
        {
            var type = candidate.DocumentTypes[typeId];
            var initial = stateRules[typeId].SingleOrDefault(m => m.From is null)?.To;
            var targets = stateRules[typeId].Where(m => m.From is not null)
                .ToDictionary(m => m.From!, m => m.To, StringComparer.Ordinal);
            var sources = targets.Keys.ToArray();
            var rules = fieldRules[typeId].ToArray();
            // A mostly populated type can have just a few gaps. Lock only the rows that need a revision.
            var fillIds = new List<Guid>();
            if (rules.Length > 0)
            {
                var active = db.Read<BusinessDocument>().Where(d => d.WorkspaceId == workspaceId && d.TypeId == typeId && !d.Archived)
                    .Select(d => new { d.DocumentId, d.Fields });
                await foreach (var row in active.AsAsyncEnumerable().WithCancellation(ct))
                    if (MissingFields(type, row.Fields, rules).Length > 0) fillIds.Add(row.DocumentId);
            }
            var ids = fillIds.ToArray();
            if (ids.Length == 0 && sources.Length == 0 && initial is null) continue;
            var docs = await db.Set<BusinessDocument>().FromSqlInterpolated($"""
                SELECT * FROM documents WHERE workspace_id = {workspaceId} AND type_id = {typeId}
                    AND NOT archived AND (document_id = ANY({ids}) OR state = ANY({sources})
                        OR ({initial is not null} AND state IS NULL))
                ORDER BY document_id FOR UPDATE
                """).ToListAsync(ct);
            foreach (var doc in docs)
            {
                var source = doc.State;
                var destination = source is null ? initial : targets.GetValueOrDefault(source, source);
                var fills = MissingFields(type, doc.Fields, rules);
                if (destination == source && fills.Length == 0) continue;
                var previous = DocumentFieldSnapshot.ActiveFields(type, doc.Fields);
                doc.State = destination;
                doc.Fields = Fill(doc.Fields, fills);
                doc.Revision++;
                doc.WriteFence++;
                var fields = DocumentFieldSnapshot.ActiveFields(type, doc.Fields);
                history.Append(workspaceId, DocumentQueries.View(doc) with { Fields = fields }, previous, "migration",
                    null, source, actor);
            }
        }

        // The numbered reservation rows follow the ordering of rules in the definition.
        // Rebuild just the types whose rules changed, in the activation transaction.
        foreach (var (typeId, previous) in live.DocumentTypes)
        {
            var next = candidate.DocumentTypes[typeId];
            var rules = next.Unique;
            if (!rules.Any(key => fieldRules[typeId].Any(b => key.Contains(b.FieldId))) &&
                previous.UniqueActiveOnly == next.UniqueActiveOnly && previous.Unique.Count == rules.Count && previous
                    .Unique.Zip(rules)
                    .All(pair => pair.First.SequenceEqual(pair.Second, StringComparer.Ordinal))) continue;

            await db.Set<UniqueValue>().Where(v => v.WorkspaceId == workspaceId && v.TypeId == typeId)
                .ExecuteDeleteAsync(ct);
            if (rules.Count == 0) continue;
            var docs = db.Read<BusinessDocument>().Where(d => d.WorkspaceId == workspaceId && d.TypeId == typeId &&
                                                              (!next.UniqueActiveOnly || !d.Archived))
                .Select(d => new { d.DocumentId, d.Fields, d.Archived });
            await foreach (var doc in docs.AsAsyncEnumerable().WithCancellation(ct))
            {
                // The tracked changes are flushed at commit. Project the same values onto the database snapshot.
                var projected = doc.Archived ? doc.Fields : Fill(doc.Fields, MissingFields(next, doc.Fields, fieldRules[typeId]));
                for (var i = 0; i < rules.Count; i++)
                    if (DocumentRepository.Digest(rules[i], projected) is { } digest)
                        db.Add(new UniqueValue
                        {
                            WorkspaceId = workspaceId, TypeId = typeId, DocumentId = doc.DocumentId,
                            Rule = i, Value = digest
                        });
            }
        }
    }

    private static FieldBackfill[] MissingFields(DocumentTypeDefinition type, JsonElement fields, IEnumerable<FieldBackfill> rules)
    {
        var fills = new List<FieldBackfill>();
        foreach (var rule in rules)
        {
            var field = type.Fields[rule.FieldId];
            if (fields.TryGetProperty(rule.FieldId, out var value) && FieldValues.HasRequiredValue(field, value))
                continue;
            if (rule.SourceFieldId is not { } source)
                fills.Add(rule);
            // Always read the original snapshot, including fields that retire in this proposal.
            else if (fields.TryGetProperty(source, out var original) && FieldValues.HasRequiredValue(field, original))
                fills.Add(rule with { Value = original });
        }
        return fills.ToArray();
    }

    private static JsonElement Fill(JsonElement fields, FieldBackfill[] missing)
    {
        if (missing.Length == 0) return fields;
        var values = fields.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
        foreach (var rule in missing) values[rule.FieldId] = rule.Value;
        return JsonSerializer.SerializeToElement(values);
    }
}
