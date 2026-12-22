using Microsoft.EntityFrameworkCore;
using OpenKern.Components.DocumentsAndRelationships.Documents.Data;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.DocumentsAndRelationships.RelationshipRules.DataAccess;

internal sealed class ReferenceTargets(OpenKernDbContext db)
{
    public Task<bool> HasIncomingLinkAsync(Guid workspaceId, Guid targetId,
        IReadOnlyList<(string TypeId, string FieldId)> blocking, CancellationToken ct)
    {
        var types = blocking.Select(rule => rule.TypeId).ToArray();
        var fields = blocking.Select(rule => rule.FieldId).ToArray();
        // Check committed owning records (including archives). Superseded revisions are historical links.
        return db.Database.SqlQuery<bool>($"""
                                           SELECT EXISTS (
                                               SELECT 1 FROM documents AS owner
                                               JOIN unnest({types}::text[], {fields}::text[]) AS rule(type_id, field_id)
                                                 ON rule.type_id = owner.type_id
                                               WHERE owner.workspace_id = {workspaceId} AND owner.document_id <> {targetId}
                                                 AND owner.fields -> rule.field_id @> to_jsonb({targetId}::uuid)
                                           ) AS "Value"
                                           """).SingleAsync(ct);
    }

    public async Task<bool> AllEligibleAsync(Guid workspaceId, string typeId, Guid[] ids, IReadOnlyList<string> states,
        CancellationToken ct)
    {
        return await EligibleIds(workspaceId, typeId, ids, states).CountAsync(ct) == ids.Length;
    }

    internal Task<Guid[]> EligibleIdsAsync(Guid workspaceId, string typeId, Guid[] ids, IReadOnlyList<string> states, CancellationToken ct)
    {
        return EligibleIds(workspaceId, typeId, ids, states).ToArrayAsync(ct);
    }

    private IQueryable<Guid> EligibleIds(Guid workspaceId, string typeId, Guid[] ids, IReadOnlyList<string> states)
    {
        var documents = db.Read<BusinessDocument>().Where(d => d.WorkspaceId == workspaceId && d.TypeId == typeId
            && ids.Contains(d.DocumentId) && !d.Archived);
        if (states.Count > 0) documents = documents.Where(d => d.State != null && states.Contains(d.State));
        return documents.Select(d => d.DocumentId);
    }
}