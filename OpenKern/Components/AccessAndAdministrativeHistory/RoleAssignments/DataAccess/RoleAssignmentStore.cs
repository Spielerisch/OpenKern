using Microsoft.EntityFrameworkCore;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.RoleAssignments.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.RoleAssignments.Data;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.AccessAndAdministrativeHistory.RoleAssignments.DataAccess;

internal sealed class RoleAssignmentStore(OpenKernDbContext db) : IRoleAssignmentStore
{
    public Task<string[]> ForActorAsync(Guid workspaceId, ActorIdentity actor, CancellationToken ct)
    {
        return db.Read<WorkspaceRoleAssignment>().Where(a =>
                a.WorkspaceId == workspaceId && a.Issuer == actor.Issuer && a.Subject == actor.Subject)
            .Select(a => a.RoleId).ToArrayAsync(ct);
    }

    public async Task<IReadOnlyList<RoleAssignment>> ListAsync(Guid workspaceId, CancellationToken ct)
    {
        return await Read(workspaceId).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<RoleAssignment>> ForRolesAsync(Guid workspaceId, string[] roleIds,
        CancellationToken ct)
    {
        return roleIds.Length == 0
            ? []
            : await db.Read<WorkspaceRoleAssignment>()
                .Where(a => a.WorkspaceId == workspaceId && roleIds.Contains(a.RoleId))
                .OrderBy(a => a.RoleId).ThenBy(a => a.Issuer).ThenBy(a => a.Subject)
                .Select(a => new RoleAssignment(a.Issuer, a.Subject, a.RoleId)).ToListAsync(ct);
    }

    public async Task<bool> SetAsync(Guid workspaceId, RoleAssignment assignment, bool grant, CancellationToken ct)
    {
        int changed;
        if (grant)
            changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                                                                     INSERT INTO workspace_role_assignments (workspace_id, issuer, subject, role_id)
                                                                     VALUES ({workspaceId}, {assignment.Issuer}, {assignment.Subject}, {assignment.RoleId})
                                                                     ON CONFLICT DO NOTHING
                                                                     """, ct);
        else
            changed = await db.Set<WorkspaceRoleAssignment>().Where(a => a.WorkspaceId == workspaceId &&
                                                                         a.Issuer == assignment.Issuer
                                                                         && a.Subject == assignment.Subject &&
                                                                         a.RoleId == assignment.RoleId)
                .ExecuteDeleteAsync(ct);
        return changed != 0;
    }

    private IQueryable<RoleAssignment> Read(Guid workspaceId)
    {
        return db.Read<WorkspaceRoleAssignment>().Where(a => a.WorkspaceId == workspaceId)
            .OrderBy(a => a.RoleId).ThenBy(a => a.Issuer).ThenBy(a => a.Subject)
            .Select(a => new RoleAssignment(a.Issuer, a.Subject, a.RoleId));
    }
}