using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.DocumentGrants.Data;
using OpenKern.Components.DocumentsAndRelationships.DocumentHistory.Data;
using OpenKern.Components.DocumentsAndRelationships.Documents.Data;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.AccessAndAdministrativeHistory.Authorization.DataAccess;

internal sealed record GrantedDocument(string TypeId, Guid DocumentId);


internal interface IDocumentAccessStore
{
    IQueryable<BusinessDocument> Readable(Guid workspaceId, string typeId, DocumentAuthority reader);
    Task<bool> AnyAsync(IQueryable<BusinessDocument> rows, CancellationToken ct);
    Task<DocumentAuthority> ResolveReferencesAsync(DocumentAuthority reader, IReadOnlySet<Guid> candidates,
        CancellationToken ct);
    Task<HashSet<Guid>> DirectReadsAsync(Guid workspaceId, ActorIdentity actor, CancellationToken ct);
    Task<List<GrantedDocument>> GrantedDocumentsAsync(Guid workspaceId, ActorIdentity actor, CancellationToken ct);
    Task<HashSet<Guid>> MatchingIdsAsync(Guid workspaceId, string typeId, DocumentAuthority actor,
        CancellationToken ct);
}

internal sealed class DocumentAccessStore(OpenKernDbContext db) : IDocumentAccessStore
{
    public Task<List<GrantedDocument>> GrantedDocumentsAsync(Guid workspaceId, ActorIdentity actor, CancellationToken ct)
    {
        return (from grant in db.Read<DocumentReadGrant>()
                join document in db.Read<BusinessDocument>() on new { grant.WorkspaceId, grant.DocumentId }
                    equals new { document.WorkspaceId, document.DocumentId }
                where grant.WorkspaceId == workspaceId && grant.Issuer == actor.Issuer && grant.Subject == actor.Subject
                select new GrantedDocument(document.TypeId, document.DocumentId)).ToListAsync(ct);
    }

    public Task<HashSet<Guid>> MatchingIdsAsync(Guid workspaceId, string typeId, DocumentAuthority actor,
        CancellationToken ct)
    {
        return Readable(workspaceId, typeId, actor).Select(d => d.DocumentId).ToHashSetAsync(ct);
    }

    public IQueryable<BusinessDocument> Readable(Guid workspaceId, string typeId, DocumentAuthority reader)
    {
        var type = reader.Definition.DocumentTypes[typeId];
        return Matching(workspaceId, typeId, reader.Actor, reader.ActionStates(type, "read"),
            reader.HasTypeGrant(typeId, "read"), reader.ConditionalReads(typeId), type.Conditions);
    }

    public Task<bool> AnyAsync(IQueryable<BusinessDocument> rows, CancellationToken ct) => rows.AnyAsync(ct);

    public async Task<DocumentAuthority> ResolveReferencesAsync(DocumentAuthority reader, IReadOnlySet<Guid> candidates,
        CancellationToken ct)
    {
        if (candidates.Count == 0 || reader.ReadQueries.Count == 0) return reader;
        var ids = candidates.ToArray();
        var scopes = new Dictionary<string, IReadOnlySet<Guid>>();
        foreach (var (type, rows) in reader.ReadQueries)
            scopes[type] = await rows.Where(d => ids.Contains(d.DocumentId)).Select(d => d.DocumentId).ToHashSetAsync(ct);
        return reader with { ReadScopes = scopes };
    }

    private IQueryable<BusinessDocument> Matching(Guid workspaceId, string typeId, ActorIdentity actor,
        string[]? states, bool fullRead, IEnumerable<ReadCondition> rules,
        IReadOnlyDictionary<string, SavedCondition> conditions)
    {
        var rows = db.Read<BusinessDocument>().Where(d => d.WorkspaceId == workspaceId && d.TypeId == typeId);
        if (states is not null) rows = rows.Where(d => states.Contains(d.State!));
        if (fullRead) return rows;

        var grants = db.Read<DocumentReadGrant>().Where(g => g.WorkspaceId == workspaceId &&
            g.Issuer == actor.Issuer && g.Subject == actor.Subject);
        Expression<Func<BusinessDocument, bool>> permitted = d => grants.Any(g => g.DocumentId == d.DocumentId);
        foreach (var rule in rules)
        {
            Expression<Func<BusinessDocument, bool>> match;
            if (rule.Condition is { } id)
                match = ConditionPredicate(actor, conditions[id]);
            else if (rule.Creator)
            {
                var created = db.Read<DocumentHistoryEntry>().Where(h => h.WorkspaceId == workspaceId &&
                    h.Revision == 1 && h.Action == "create" && h.ActorIssuer == actor.Issuer &&
                    h.ActorSubject == actor.Subject);
                match = d => created.Any(h => h.DocumentId == d.DocumentId);
            }
            else if (rule.AssigneeField is { } field)
                match = d => d.Fields.GetProperty(field).GetString() == actor.Subject;
            else
                match = d => rule.States!.Contains(d.State!);

            var document = permitted.Parameters[0];
            permitted = Expression.Lambda<Func<BusinessDocument, bool>>(
                Expression.OrElse(permitted.Body, Expression.Invoke(match, document)), document);
        }
        return rows.Where(permitted);
    }

    private static Expression<Func<BusinessDocument, bool>> ConditionPredicate(ActorIdentity actor, SavedCondition condition)
    {
        var field = condition.Field;
        var literal = JsonSerializer.SerializeToElement(
            new Dictionary<string, JsonElement> { [field] = condition.Operand(actor.Subject) });
        Expression<Func<BusinessDocument, bool>> predicate = condition.Operator == "equals"
            ? d => EF.Functions.JsonContains(d.Fields, literal)
            : d => EF.Functions.JsonExists(d.Fields, field) && !EF.Functions.JsonContains(d.Fields, literal);
        return predicate;
    }

    public Task<HashSet<Guid>> DirectReadsAsync(Guid workspaceId, ActorIdentity actor, CancellationToken ct)
    {
        return db.Read<DocumentReadGrant>().Where(g =>
                g.WorkspaceId == workspaceId && g.Issuer == actor.Issuer && g.Subject == actor.Subject)
            .Select(g => g.DocumentId).ToHashSetAsync(ct);
    }
}
