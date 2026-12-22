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

// Null DirectIds means the actor has type-wide read access, still subject to the allowed states.
internal sealed record DocumentReadFilter(string[]? AllowedStates, Guid[]? DirectIds, ReadCondition[] Rules,
    IReadOnlyDictionary<string, SavedCondition> Conditions);

internal interface IDocumentAccessStore
{
    Task<HashSet<Guid>> DirectReadsAsync(Guid workspaceId, ActorIdentity actor, CancellationToken ct);
    Task<List<GrantedDocument>> GrantedDocumentsAsync(Guid workspaceId, ActorIdentity actor, CancellationToken ct);
    Task<HashSet<Guid>> MatchingIdsAsync(Guid workspaceId, string typeId, ActorIdentity actor,
        DocumentReadFilter filter, CancellationToken ct);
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

    public Task<HashSet<Guid>> MatchingIdsAsync(Guid workspaceId, string typeId, ActorIdentity actor,
        DocumentReadFilter filter, CancellationToken ct)
    {
        var rows = db.Read<BusinessDocument>().Where(d => d.WorkspaceId == workspaceId && d.TypeId == typeId);
        if (filter.AllowedStates is { } states) rows = rows.Where(d => states.Contains(d.State!));
        if (filter.DirectIds is { } ids)
        {
            var permitted = rows.Where(d => ids.Contains(d.DocumentId));
            foreach (var rule in filter.Rules)
            {
                IQueryable<BusinessDocument> matches;
                if (rule.Condition is { } id)
                {
                    var condition = filter.Conditions[id];
                    var predicate = ConditionPredicate(actor, condition);
                    matches = rows.Where(predicate);
                }
                else if (rule.Creator)
                {
                    var created = db.Read<DocumentHistoryEntry>().Where(h => h.WorkspaceId == workspaceId &&
                        h.Revision == 1
                        && h.Action == "create" && h.ActorIssuer == actor.Issuer &&
                        h.ActorSubject == actor.Subject);
                    matches = rows.Where(d => created.Any(h => h.DocumentId == d.DocumentId));
                }
                else if (rule.AssigneeField is { } field)
                {
                    matches = rows.Where(d => d.Fields.GetProperty(field).GetString() == actor.Subject);
                }
                else
                {
                    matches = rows.Where(d => rule.States!.Contains(d.State!));
                }

                permitted = permitted.Concat(matches);
            }

            rows = permitted;
        }

        return rows.Select(d => d.DocumentId).ToHashSetAsync(ct);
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
