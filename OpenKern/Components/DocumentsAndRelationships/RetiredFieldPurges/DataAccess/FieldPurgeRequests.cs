using Microsoft.EntityFrameworkCore;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.RetiredFieldPurges.Data;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.DocumentsAndRelationships.RetiredFieldPurges.DataAccess;

internal interface IFieldPurgeRequests
{
    Task<(FieldPurgeRequest Request, bool Created)> CreateOrGetAsync(Guid workspaceId, string typeId, string fieldId,
        ActorIdentity actor, DateTimeOffset now, CancellationToken ct);

    Task<FieldPurgeRequest?> GetForExecutionAsync(Guid workspaceId, Guid id, CancellationToken ct);

    Task<FieldPurgeRequest> CompleteAsync(Guid workspaceId, Guid id, ActorIdentity actor, DateTimeOffset now,
        CancellationToken ct);
}

internal sealed class FieldPurgeRequests(OpenKernDbContext db) : IFieldPurgeRequests
{
    public async Task<(FieldPurgeRequest Request, bool Created)> CreateOrGetAsync(Guid workspaceId,
        string typeId, string fieldId, ActorIdentity actor, DateTimeOffset now, CancellationToken ct)
    {
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                                                                      INSERT INTO field_purge_requests
                                                                          (workspace_id, id, type_id, field_id, requested_by_issuer, requested_by_subject, requested_at)
                                                                      VALUES ({workspaceId}, {Guid.NewGuid()}, {typeId}, {fieldId}, {actor.Issuer}, {actor.Subject}, {now})
                                                                      ON CONFLICT (workspace_id, type_id, field_id) DO NOTHING
                                                                      """, ct);
        var request = await db.Read<FieldPurgeRequest>().SingleAsync(p =>
            p.WorkspaceId == workspaceId && p.TypeId == typeId && p.FieldId == fieldId, ct);
        return (request, inserted == 1);
    }

    public Task<FieldPurgeRequest?> GetForExecutionAsync(Guid workspaceId, Guid id, CancellationToken ct)
    {
        return db.Set<FieldPurgeRequest>().FromSqlInterpolated($"""
                                                                SELECT * FROM field_purge_requests WHERE workspace_id = {workspaceId} AND id = {id} FOR UPDATE
                                                                """).AsNoTracking().SingleOrDefaultAsync(ct);
    }

    public async Task<FieldPurgeRequest> CompleteAsync(Guid workspaceId, Guid id, ActorIdentity actor,
        DateTimeOffset now, CancellationToken ct)
    {
        var request = db.Set<FieldPurgeRequest>().Where(p => p.WorkspaceId == workspaceId && p.Id == id);
        await request.ExecuteUpdateAsync(update => update
            .SetProperty(p => p.ExecutedByIssuer, actor.Issuer)
            .SetProperty(p => p.ExecutedBySubject, actor.Subject)
            .SetProperty(p => p.ExecutedAt, now), ct);
        return await request.AsNoTracking().SingleAsync(ct);
    }
}