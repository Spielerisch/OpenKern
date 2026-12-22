using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Data;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.DataAccess;

internal sealed class DocumentRepository(OpenKernDbContext db) : IDocumentFieldErasure
{
    private static readonly JsonElement EmptyFields =
        JsonSerializer.SerializeToElement(new Dictionary<string, string>());

    public Task PurgeFieldAsync(Guid workspaceId, string typeId, string fieldId, CancellationToken ct)
    {
        return db.Database.ExecuteSqlInterpolatedAsync($"""
                                                        UPDATE documents SET fields = fields - {fieldId}::text
                                                        WHERE workspace_id = {workspaceId} AND type_id = {typeId} AND fields ? {fieldId}
                                                        """, ct);
    }

    public async Task<BusinessDocument> GetAsync(Guid workspaceId, Guid id, bool tracking, CancellationToken ct)
    {
        // Take the write lock before evaluating revision checks or pending attempts.
        // Under SERIALIZABLE a competing update restarts with a fresh document.
        var query = tracking
            ? db.Set<BusinessDocument>().FromSqlInterpolated(
                $"SELECT * FROM documents WHERE workspace_id = {workspaceId} AND document_id = {id} FOR UPDATE")
            : db.Read<BusinessDocument>().Where(d => d.WorkspaceId == workspaceId && d.DocumentId == id);
        return await query.SingleOrDefaultAsync(ct)
               ?? throw new WorkspaceProblemException(404, "document_not_found", "The document was not found.");
    }

    public Task<bool> HasRecordsAsync(Guid workspace, string type, IReadOnlySet<Guid> readable, CancellationToken ct)
    {
        var ids = readable.ToArray();
        return db.Read<BusinessDocument>()
            .AnyAsync(d => d.WorkspaceId == workspace && d.TypeId == type && ids.Contains(d.DocumentId), ct);
    }

    public Task<List<BusinessDocument>> ActiveByIdsAsync(Guid workspace, string type, Guid[] ids, CancellationToken ct)
    {
        return db.Read<BusinessDocument>().Where(d =>
                d.WorkspaceId == workspace && d.TypeId == type && !d.Archived && ids.Contains(d.DocumentId))
            .ToListAsync(ct);
    }

    private IQueryable<BusinessDocument> ReadableRows(Guid workspace, string type, DocumentAuthority reader)
    {
        var query = db.Read<BusinessDocument>()
            .Where(d => d.WorkspaceId == workspace && d.TypeId == type);
        if (reader.ReadableDocumentIds(type) is not { } readable) return query;
        var ids = readable.ToArray();
        return query.Where(d => ids.Contains(d.DocumentId));
    }

    public async Task<(List<BusinessDocument> Rows, long Total)> ActivePageAsync(Guid workspace, string type,
        DocumentAuthority reader, string[] states, int offset, int limit, CancellationToken ct, IQueryable<Guid>? matches,
        string? referenceText)
    {
        var query = ReadableRows(workspace, type, reader).Where(d => !d.Archived);
        if (matches is not null) query = query.Where(d => matches.Contains(d.DocumentId));
        if (states.Length > 0) query = query.Where(d => states.Contains(d.State!));
        if (!string.IsNullOrEmpty(referenceText))
            query = MatchReferenceLabel(query, workspace, type, reader, referenceText);
        var total = await query.LongCountAsync(ct);
        return (await query.OrderBy(d => d.DocumentId).Skip(offset).Take(limit).ToListAsync(ct), total);
    }

    private sealed class NamedDocument
    {
        public required BusinessDocument Row { get; init; }
        public string? Display { get; init; }
        public string Links { get; init; } = "";
    }

    private static IQueryable<NamedDocument> NamedRows(IQueryable<BusinessDocument> rows, string type,
        DocumentAuthority reader)
    {
        var model = reader.Definition.DocumentTypes[type];
        if (model.DisplayField is not { } display || !reader.CanReadField(type, display))
            return rows.Select(d => new NamedDocument { Row = d, Display = null, Links = "" });
        var states = reader.FieldReadStates(model.Fields[display]).ToArray();
        return rows.Select(d => new NamedDocument
        {
            Row = d,
            Display = !d.Archived && (states.Length == 0 || states.Contains(d.State!)) &&
                      !string.IsNullOrWhiteSpace(d.Fields.GetProperty(display).GetString())
                ? d.Fields.GetProperty(display).GetString() : null,
            Links = ""
        });
    }

    // Match the same visible identity as ActiveLabelsAsync, before counting or paging.
    private IQueryable<BusinessDocument> MatchReferenceLabel(IQueryable<BusinessDocument> rows, Guid workspace,
        string type, DocumentAuthority reader, string text)
    {
        const string separator = " · ";
        var model = reader.Definition.DocumentTypes[type];
        var names = NamedRows(rows, type, reader);
        foreach (var (field, rule) in model.Fields)
        {
            if (rule.TargetType is not { } target || rule.Multiple || !reader.CanSeeField(type, field)) continue;
            var states = reader.FieldReadStates(rule).ToArray();
            var targets = NamedRows(ReadableRows(workspace, target, reader), target, reader)
                .Select(d => new
                {
                    Id = (string?)d.Row.DocumentId.ToString(),
                    Label = d.Display ?? d.Row.Number ?? d.Row.DocumentId.ToString()
                });
            names = from owner in names
                join link in targets on owner.Row.Fields.GetProperty(field).GetString()
                    equals link.Id into links
                from link in links.DefaultIfEmpty()
                select new NamedDocument
                {
                    Row = owner.Row,
                    Display = owner.Display,
                    Links = owner.Links + (link.Id != null && (states.Length == 0 || states.Contains(owner.Row.State!))
                        ? separator + link.Label : "")
                };
        }

        var hasDisplay = model.DisplayField is not null;
        return from name in names
            let number = name.Row.Number
            let label = name.Display ?? (hasDisplay && number != null ? number :
                name.Links != "" ? name.Links.Substring(separator.Length) : number ?? name.Row.DocumentId.ToString())
            let caption = number != null && number != label ? number + separator + label : label
            let phrase = EF.Functions.Collate(text, "default").ToLower()
            where caption.ToLower().Contains(phrase)
            select name.Row;
    }

    public async Task<(List<BusinessDocument> Rows, long Total)> ArchivePageAsync(Guid workspace,
        DocumentAuthority actor,
        IEnumerable<string> types, int offset, int limit, CancellationToken ct, IQueryable<Guid>? matches)
    {
        var archived = db.Read<BusinessDocument>().Where(d => d.WorkspaceId == workspace && d.Archived);
        if (matches is not null) archived = archived.Where(d => matches.Contains(d.DocumentId));
        IQueryable<BusinessDocument>? visible = null;
        foreach (var type in types)
        {
            var rows = archived.Where(d => d.TypeId == type);
            if (actor.ReadableDocumentIds(type) is { } grants)
            {
                if (grants.Count == 0) continue;
                var ids = grants.ToArray();
                rows = rows.Where(d => ids.Contains(d.DocumentId));
            }

            visible = visible is null ? rows : visible.Concat(rows);
        }

        if (visible is null) return ([], 0);
        var total = await visible.LongCountAsync(ct);
        return (await visible.OrderBy(d => d.DocumentId).Skip(offset).Take(limit).ToListAsync(ct), total);
    }

    internal static string DisplayName(BusinessDocument row, DocumentAuthority actor)
    {
        var display = actor.Definition.DocumentTypes[row.TypeId].DisplayField;
        if (!row.Archived && display is not null &&
            actor.ForRecord(row.State, row.Fields).CanReadField(row.TypeId, display)
            && row.Fields.TryGetProperty(display, out var value) && value.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(value.GetString())) return value.GetString()!;
        return row.Number ?? row.DocumentId.ToString("D");
    }

    public async Task<Dictionary<Guid, string>> ReferenceLabelsAsync(Guid workspace, Guid[] ids,
        DocumentAuthority actor, CancellationToken ct)
    {
        if (ids.Length == 0) return [];
        var targets = await db.Read<BusinessDocument>()
            .Where(d => d.WorkspaceId == workspace && ids.Contains(d.DocumentId)).ToListAsync(ct);
        return targets.Where(d => actor.CanReadDocument(d.TypeId, d.DocumentId))
            .ToDictionary(d => d.DocumentId, d => DisplayName(d, actor));
    }

    public void Create(BusinessDocument document)
    {
        db.Add(document);
    }

    public async Task SetArchiveReservationsAsync(BusinessDocument doc, DocumentTypeDefinition type,
        bool archiving, JsonElement restoredFields, CancellationToken ct)
    {
        if (archiving)
        {
            if (type.UniqueActiveOnly && type.Unique.Count > 0)
                await db.Set<UniqueValue>()
                    .Where(v => v.WorkspaceId == doc.WorkspaceId && v.DocumentId == doc.DocumentId)
                    .ExecuteDeleteAsync(ct);
            return;
        }

        // An active-only archive holds no reservations. Reacquire every populated
        // key even when its archived and restored field values are identical.
        var previous = type.UniqueActiveOnly ? EmptyFields : doc.Fields;
        await SetUniqueValuesAsync(doc, type.Unique, previous, restoredFields, ct);
    }

    public async Task CheckUniqueValuesAsync(BusinessDocument document, IReadOnlyList<IReadOnlyList<string>> rules,
        JsonElement next, CancellationToken ct)
    {
        for (var i = 0; i < rules.Count; i++)
        {
            var digest = Digest(rules[i], next);
            if (digest is not null && await db.Read<UniqueValue>().AnyAsync(v =>
                    v.WorkspaceId == document.WorkspaceId &&
                    v.TypeId == document.TypeId && v.Rule == i && v.Value == digest &&
                    v.DocumentId != document.DocumentId, ct))
                throw new WorkspaceProblemException(409, "unique_conflict", "The document violates a uniqueness rule.");
        }
    }

    public async Task SetUniqueValuesAsync(BusinessDocument doc, IReadOnlyList<IReadOnlyList<string>> rules,
        JsonElement previous, JsonElement next, CancellationToken ct)
    {
        for (var i = 0; i < rules.Count; i++)
        {
            var oldValue = Digest(rules[i], previous);
            var newValue = Digest(rules[i], next);
            if (oldValue.AsSpan().SequenceEqual(newValue)) continue;

            var ruleIndex = i;
            if (oldValue is not null)
                await db.Set<UniqueValue>().Where(v => v.WorkspaceId == doc.WorkspaceId &&
                                                       v.DocumentId == doc.DocumentId && v.Rule == ruleIndex)
                    .ExecuteDeleteAsync(ct);
            if (newValue is not null)
                db.Add(new UniqueValue
                {
                    WorkspaceId = doc.WorkspaceId, DocumentId = doc.DocumentId,
                    TypeId = doc.TypeId, Rule = ruleIndex, Value = newValue
                });
        }
    }

    internal static byte[]? Digest(IReadOnlyList<string> fields, JsonElement values)
    {
        using var bytes = new MemoryStream();
        using var writer = new Utf8JsonWriter(bytes);
        writer.WriteStartArray();
        foreach (var field in fields)
        {
            if (!values.TryGetProperty(field, out var value) || value.ValueKind == JsonValueKind.Null ||
                (value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString())))
                return null;
            // PostgreSQL jsonb can rewrite exponent notation on readback.
            if (value.ValueKind == JsonValueKind.Number)
                writer.WriteRawValue(value.GetDecimal().ToString("G29", CultureInfo.InvariantCulture));
            else
                value.WriteTo(writer);
        }

        writer.WriteEndArray();
        writer.Flush();
        return SHA256.HashData(bytes.ToArray());
    }
}
