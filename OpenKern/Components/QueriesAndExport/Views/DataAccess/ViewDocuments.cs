using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Data;
using OpenKern.Components.QueriesAndExport.Search.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.QueriesAndExport.Views.DataAccess;

internal sealed class ViewDocuments(OpenKernDbContext db, ICollectionSearch search)
{
    public IQueryable<BusinessDocument> Search(IQueryable<BusinessDocument> owners,
        DocumentAuthority reader, string typeId, string? text)
    {
        var matches = search.MatchingIds(owners, reader, typeId, text);
        return matches is null ? owners : owners.Where(row => matches.Contains(row.DocumentId));
    }

    public async Task<IQueryable<BusinessDocument>?> ReadableTypeAsync(Guid workspaceId, string typeId,
        DocumentAuthority reader, CancellationToken ct)
    {
        if (!reader.ReadQueries.TryGetValue(typeId, out var allowed))
            return db.Read<BusinessDocument>().Where(d => d.WorkspaceId == workspaceId && d.TypeId == typeId);
        if (reader.HasTypeGrant(typeId, "read") || reader.ConditionalReads(typeId).Any()) return allowed;
        return await allowed.AnyAsync(ct) ? allowed : null;
    }

    public static IQueryable<BusinessDocument> Exportable(IQueryable<BusinessDocument> rows, Guid[] batchIds,
        string[]? states)
    {
        if (batchIds.Length > 0) rows = rows.Where(d => batchIds.Contains(d.DocumentId));
        return states is null ? rows : rows.Where(d => states.Contains(d.State!));
    }

    public static IQueryable<BusinessDocument> WithReadableReference(IQueryable<BusinessDocument> rows, string field,
        IQueryable<BusinessDocument> grants)
    {
        var ids = grants.Select(target => target.DocumentId.ToString());
        return rows.Where(d => ids.Contains(d.Fields.GetProperty(field).GetString()!));
    }

    public static Task<bool> HasReadableStateAsync(IQueryable<BusinessDocument> rows, string[] allowed,
        CancellationToken ct)
    {
        return rows.AnyAsync(d => allowed.Contains(d.State!), ct);
    }

    public static IQueryable<BusinessDocument> InScope(IQueryable<BusinessDocument> rows, string scope)
    {
        return scope == "both" ? rows : rows.Where(d => d.Archived == (scope == "archived"));
    }

    public static Task<List<string?>> StatesAsync(IQueryable<BusinessDocument> rows, CancellationToken ct)
    {
        return rows.Select(d => d.State).Distinct().ToListAsync(ct);
    }

    public static IQueryable<BusinessDocument> Matching(IQueryable<BusinessDocument> owners,
        DocumentTypeDefinition type,
        SharedViewDefinition view, string scope)
    {
        var rows = InScope(owners, scope);
        return view.Filter is { } filter ? rows.Where(Predicate(type, filter)) : rows;
    }

    public static Task<Dictionary<string, long>> StateCountsAsync(IQueryable<BusinessDocument> matching,
        CancellationToken ct)
    {
        return matching.Where(d => d.State != null).GroupBy(d => d.State!)
            .Select(g => new { State = g.Key, Count = g.LongCount() })
            .ToDictionaryAsync(g => g.State, g => g.Count, ct);
    }

    public async Task<long> CountGroupsAsync(Guid workspaceId, string typeId, string fieldId,
        IQueryable<BusinessDocument> matching,
        DocumentAuthority reader, CancellationToken ct)
    {
        var field = reader.Definition.DocumentTypes[typeId].Fields[fieldId];
        var targets = await ReadableTypeAsync(workspaceId, field.TargetType!, reader, ct);
        if (targets is null) return 0;
        var states = reader.FieldReadStates(field).ToArray();
        if (states.Length > 0) matching = matching.Where(d => states.Contains(d.State!));
        var groups = matching.Where(d => EF.Functions.JsonExists(d.Fields, fieldId))
            .Select(d => d.Fields.GetProperty(fieldId).GetString());
        return await targets.LongCountAsync(target => groups.Contains(target.DocumentId.ToString()), ct);
    }

    public async Task<Dictionary<Guid, string>> ReferenceLabelsAsync(Guid workspaceId, IReadOnlySet<Guid> ids,
        DocumentAuthority reader,
        CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var requested = ids.ToArray();
        var rows = await db.Read<BusinessDocument>()
            .Where(d => d.WorkspaceId == workspaceId && requested.Contains(d.DocumentId))
            .Select(d => new { d.DocumentId, d.TypeId, d.State, d.Fields, d.Number, d.Archived }).ToListAsync(ct);
        var labels = new Dictionary<Guid, string>();
        foreach (var row in rows)
        {
            if (!reader.CanReadDocument(row.TypeId, row.DocumentId)) continue;
            var display = reader.Definition.DocumentTypes[row.TypeId].DisplayField;
            if (!row.Archived && display is not null &&
                reader.ForRecord(row.State, row.Fields).CanReadField(row.TypeId, display) &&
                row.Fields.TryGetProperty(display, out var value) && value.ValueKind == JsonValueKind.String &&
                value.GetString() is { } name && !string.IsNullOrWhiteSpace(name))
                labels[row.DocumentId] = name;
            else if (row.Number is not null) labels[row.DocumentId] = row.Number;
        }

        return labels;
    }

    public async Task<(List<DocumentView> Page, long Total)> PageAsync(IQueryable<BusinessDocument> rows,
        DocumentTypeDefinition type,
        SharedViewDefinition view, string scope, int offset, int limit, CancellationToken ct, bool includeTotal)
    {
        rows = Matching(rows, type, view, scope);
        var total = includeTotal ? await rows.LongCountAsync(ct) : 0;
        var page = await Ordered(rows, type, view).Skip(offset).Take(limit)
            .Select(d => new DocumentView(d.DocumentId, d.TypeId, d.Number, d.State, d.Revision, d.Fields)
                { Archived = d.Archived })
            .ToListAsync(ct);
        return (page, total);
    }

    public static IOrderedQueryable<BusinessDocument> Ordered(IQueryable<BusinessDocument> rows,
        DocumentTypeDefinition type, SharedViewDefinition view)
    {
        var field = view.Sort.Field;
        var descending = view.Sort.Direction == "desc";
        var presentFirst = rows.OrderBy(d => !EF.Functions.JsonExists(d.Fields, field));
        var ordered = field.Length == 0 ? rows.OrderBy(d => d.DocumentId) : type.Fields[field].Type == "quantity"
            ? Sort(presentFirst, d => d.Fields.GetProperty(field).GetDecimal(), descending)
            : Sort(presentFirst, d => EF.Functions.Collate(d.Fields.GetProperty(field).GetString()!, "C"), descending);
        return ordered.ThenBy(d => d.DocumentId);
    }

    private static IOrderedQueryable<BusinessDocument> Sort<T>(IOrderedQueryable<BusinessDocument> rows,
        Expression<Func<BusinessDocument, T>> key, bool descending)
    {
        return descending ? rows.ThenByDescending(key) : rows.ThenBy(key);
    }

    private static Expression<Func<BusinessDocument, bool>> Predicate(DocumentTypeDefinition type, ViewFilter filter)
    {
        var document = Expression.Parameter(typeof(BusinessDocument), "document");
        var all = filter.Match == "all";
        Expression body = Expression.Constant(all);
        var clauses = filter.Conditions.Select(condition => Comparison(type, condition))
            .Concat((filter.Groups ?? []).Select(group => Predicate(type, group)));
        foreach (var clause in clauses)
        {
            var term = Expression.Invoke(clause, document);
            body = all ? Expression.AndAlso(body, term) : Expression.OrElse(body, term);
        }

        return Expression.Lambda<Func<BusinessDocument, bool>>(body, document);
    }

    private static Expression<Func<BusinessDocument, bool>> Comparison(DocumentTypeDefinition type,
        ViewCondition condition)
    {
        var value = condition.Value;
        var equal = condition.Operator == "equals";
        if (condition.Field is not { } field)
        {
            if (condition.Operator == "isEmpty") return d => d.State == null;
            if (condition.Operator == "isNotEmpty") return d => d.State != null;
            if (condition.Operator is "in" or "notIn")
            {
                var states = value.EnumerateArray().Select(v => v.GetString()).ToArray();
                return condition.Operator == "in" ? d => states.Contains(d.State) :
                    d => d.State != null && !states.Contains(d.State);
            }
            var state = value.GetString();
            return equal ? d => d.State == state : d => d.State != null && d.State != state;
        }

        if (condition.Operator == "lengthGreaterThan")
        {
            var length = (int)value.GetDecimal();
            // Apply Length to SQL text. Npgsql treats a member directly after GetString() as another JSON path segment.
            return d => EF.Functions.Collate(d.Fields.GetProperty(field).GetString()!, "C").Length > length;
        }

        var kind = type.Fields[field].Type;
        var op = condition.Operator;
        if (op is "isEmpty" or "isNotEmpty")
        {
            if (kind == "text" && condition.Measure is null)
                return op == "isEmpty" ? d => !EF.Functions.JsonExists(d.Fields, field) || d.Fields.GetProperty(field).GetString() == "" :
                    d => EF.Functions.JsonExists(d.Fields, field) && d.Fields.GetProperty(field).GetString() != "";
            return op == "isEmpty" ? d => !EF.Functions.JsonExists(d.Fields, field) : d => EF.Functions.JsonExists(d.Fields, field);
        }
        if (op is "contains" or "notContains" or "startsWith" or "endsWith")
        {
            // Escape the user's literal before adding our own LIKE wildcards.
            var literalText = value.GetString()!.Replace("!", "!!").Replace("%", "!%").Replace("_", "!_");
            var pattern = (op == "startsWith" ? "" : "%") + literalText + (op == "endsWith" ? "" : "%");
            return op == "notContains" ? d => EF.Functions.JsonExists(d.Fields, field) &&
                !EF.Functions.ILike(d.Fields.GetProperty(field).GetString()!, pattern, "!") :
                d => EF.Functions.ILike(d.Fields.GetProperty(field).GetString()!, pattern, "!");
        }

        if (condition.Measure == "length" || op is not ("equals" or "notEquals"))
        {
            Expression<Func<BusinessDocument, bool>> exists = d => EF.Functions.JsonExists(d.Fields, field);
            return Expression.Lambda<Func<BusinessDocument, bool>>(Expression.AndAlso(exists.Body,
                OrderedComparison(kind, condition, field, exists.Parameters[0])), exists.Parameters);
        }

        if (type.Fields[field].Type == "reference")
            value = JsonSerializer.SerializeToElement(Guid.Parse(value.GetString()!));
        var literal = JsonSerializer.SerializeToElement(new Dictionary<string, JsonElement> { [field] = value });
        return equal
            ? d => EF.Functions.JsonContains(d.Fields, literal)
            : d => EF.Functions.JsonExists(d.Fields, field) && !EF.Functions.JsonContains(d.Fields, literal);
    }

    private static Expression OrderedComparison(string kind, ViewCondition term, string field, ParameterExpression row)
    {
        Expression Compare(JsonElement bound, ExpressionType comparison)
        {
            if (kind == "date")
            {
                var date = bound.GetString();
                Expression<Func<BusinessDocument, int>> order = d =>
                    string.Compare(EF.Functions.Collate(d.Fields.GetProperty(field).GetString()!, "C"), date);
                return Expression.MakeBinary(comparison, Expression.Invoke(order, row), Expression.Constant(0));
            }

            var number = bound.GetDecimal();
            Expression<Func<BusinessDocument, decimal>> scalar = term.Measure == "length"
                ? d => EF.Functions.Collate(d.Fields.GetProperty(field).GetString()!, "C").Length
                : d => d.Fields.GetProperty(field).GetDecimal();
            return Expression.MakeBinary(comparison, Expression.Invoke(scalar, row), Expression.Constant(number));
        }

        if (term.Operator is "between" or "outside")
        {
            var within = Expression.AndAlso(Compare(term.Value[0], ExpressionType.GreaterThanOrEqual),
                Compare(term.Value[1], ExpressionType.LessThanOrEqual));
            return term.Operator == "outside" ? Expression.Not(within) : within;
        }
        return Compare(term.Value, term.Operator switch
        {
            "equals" => ExpressionType.Equal, "notEquals" => ExpressionType.NotEqual,
            "greaterThan" => ExpressionType.GreaterThan, "lessThan" => ExpressionType.LessThan,
            "greaterOrEqual" => ExpressionType.GreaterThanOrEqual, "lessOrEqual" => ExpressionType.LessThanOrEqual,
            _ => throw new InvalidOperationException("Unknown ordered comparison.")
        });
    }
}
