using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Data;
using OpenKern.Components.QueriesAndExport.Search.Contracts;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.QueriesAndExport.Search.DataAccess;

internal sealed class SearchStore(OpenKernDbContext db) : ICollectionSearch
{
    public Task<DocumentMatch?> NumberAsync(Guid workspaceId, string number, CancellationToken ct)
    {
        return db.Read<BusinessDocument>().Where(d => d.WorkspaceId == workspaceId && d.Number == number)
            .Select(d =>
                new DocumentMatch(d.DocumentId, d.TypeId, d.Number, d.State, d.Revision, d.Archived, null, null))
            .SingleOrDefaultAsync(ct);
    }

    private sealed class SearchHit
    {
        public Guid DocumentId { get; init; }
        public int Priority { get; init; }
        public string? Excerpt { get; init; }
    }

    public IQueryable<Guid>? MatchingIds(Guid workspaceId, DocumentAuthority reader, string? typeId, string? text)
    {
        return MatchingIds(db.Read<BusinessDocument>().Where(d => d.WorkspaceId == workspaceId), reader, typeId, text);
    }

    public IQueryable<Guid>? MatchingIds(IQueryable<BusinessDocument> candidates, DocumentAuthority reader,
        string? typeId, string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        if (text.Contains('\0'))
            throw new WorkspaceProblemException(400, "invalid_search", "Supply valid search text.");
        var hits = Hits(candidates, reader, new SearchRequest { Text = text, TypeId = typeId });
        return hits?.Select(hit => hit.DocumentId) ?? candidates.Where(d => false).Select(d => d.DocumentId);
    }

    private const int ExactNumber = 0, PartialNumber = 1, FirstField = 2;

    private static IQueryable<SearchHit>? Hits(IQueryable<BusinessDocument> workspace, DocumentAuthority actor,
        SearchRequest request)
    {
        // Numbers precede configured fields when one document matches in several places.
        IQueryable<SearchHit>? matches = null;
        foreach (var (type, definition) in actor.Definition.DocumentTypes)
        {
            if (request.TypeId is not null && request.TypeId != type) continue;
            var rows = workspace.Where(d => d.TypeId == type);
            if (actor.ReadQueries.TryGetValue(type, out var readable))
            {
                var permitted = readable.Select(d => d.DocumentId);
                rows = rows.Where(d => permitted.Contains(d.DocumentId));
            }
            else if (actor.ReadableDocumentIds(type) is { } grants)
            {
                var ids = grants.ToArray();
                if (ids.Length == 0) continue;
                rows = rows.Where(d => ids.Contains(d.DocumentId));
            }

            if (request.IncludeNumber)
            {
                var numbered = from row in rows
                    let key = row.Number!.ToLower()
                    let query = EF.Functions.Collate(request.Text, "default").ToLower()
                    where row.Number != null && key.Contains(query)
                    select new SearchHit
                    {
                        DocumentId = row.DocumentId,
                        Priority = key == query ? ExactNumber : PartialNumber,
                        Excerpt = row.Number
                    };
                matches = matches is null ? numbered : matches.Concat(numbered);
            }

            for (var index = 0; index < definition.SearchFields.Count; index++)
            {
                var field = definition.SearchFields[index];
                if (!actor.CanSeeField(type, field)) continue;
                var candidates = rows;
                var states = actor.FieldReadStates(definition.Fields[field]).ToArray();
                if (states.Length > 0) candidates = candidates.Where(d => states.Contains(d.State!));
                var priority = FirstField + index;
                // Locate the literal and slice the original value in the same database collation.
                var hits = from row in candidates
                    let value = row.Fields.GetProperty(field).GetString()!
                    let position = value.ToLower().IndexOf(EF.Functions.Collate(request.Text, "default").ToLower())
                    where position >= 0
                    select new SearchHit
                    {
                        DocumentId = row.DocumentId, Priority = priority, Excerpt = value.Substring(position, 160)
                    };
                matches = matches is null ? hits : matches.Concat(hits);
            }
        }

        return matches;
    }

    public async Task<SearchPage> SearchAsync(Guid workspaceId, DocumentAuthority actor, SearchRequest request,
        CancellationToken ct)
    {
        var workspace = db.Read<BusinessDocument>().Where(d => d.WorkspaceId == workspaceId);
        if (request.Scope != "both") workspace = workspace.Where(d => d.Archived == (request.Scope == "archived"));
        var matches = Hits(workspace, actor, request);
        if (matches is null) return new SearchPage([], 0);
        var best = matches.GroupBy(hit => hit.DocumentId)
            .Select(group => new
            {
                DocumentId = group.Key,
                Priority = group.Min(hit => hit.Priority),
                Excerpt = EF.Functions.ArrayAgg(group.OrderBy(hit => hit.Priority).Select(hit => hit.Excerpt))[0]
            });
        var total = await best.LongCountAsync(ct);
        var page = await (from hit in best
            join row in workspace on hit.DocumentId equals row.DocumentId
            orderby hit.Priority == ExactNumber descending, row.DocumentId
            select new { Row = row, hit.Priority, hit.Excerpt }).Skip(request.Offset).Take(request.Limit).ToListAsync(ct);
        var labels = new DefinitionLabels(actor.Definition, request.Language);
        var pageLabels = page.Select(d => d.Row.TypeId).Distinct().ToDictionary(type => type, labels.TypeLabels);
        var items = new List<DocumentMatch>();
        foreach (var item in page)
        {
            var row = item.Row;
            var reader = actor.ForRecord(row.State, row.Fields);
            var display = actor.Definition.DocumentTypes[row.TypeId].DisplayField;
            var label = display is not null && reader.CanReadField(row.TypeId, display) &&
                        row.Fields.TryGetProperty(display, out var title) && title.ValueKind == JsonValueKind.String
                ? title.GetString() : null;
            var match = new DocumentMatch(row.DocumentId, row.TypeId, row.Number, row.State, row.Revision, row.Archived)
                { Label = label };
            if (item.Priority >= FirstField)
            {
                var field = actor.Definition.DocumentTypes[row.TypeId].SearchFields[item.Priority - FirstField];
                match = match with
                {
                    Field = field,
                    FieldLabel = pageLabels[row.TypeId].Fields[field],
                    Excerpt = item.Excerpt
                };
            }
            items.Add(match);
        }

        return new SearchPage(items, total);
    }
}
