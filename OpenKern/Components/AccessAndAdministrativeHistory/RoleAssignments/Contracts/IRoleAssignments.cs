using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;

namespace OpenKern.Components.AccessAndAdministrativeHistory.RoleAssignments.Contracts;

public interface IRoleAssignments
{
    Task<IReadOnlyList<RoleAssignment>> ListAsync(Guid workspaceId, CancellationToken ct);
    Task SetAsync(Guid workspaceId, RoleAssignment assignment, bool grant, CancellationToken ct);
}

internal interface IRoleAssignmentStore
{
    Task<string[]> ForActorAsync(Guid workspaceId, ActorIdentity actor, CancellationToken ct);
    Task<IReadOnlyList<RoleAssignment>> ListAsync(Guid workspaceId, CancellationToken ct);
    Task<IReadOnlyList<RoleAssignment>> ForRolesAsync(Guid workspaceId, string[] roleIds, CancellationToken ct);
    Task<bool> SetAsync(Guid workspaceId, RoleAssignment assignment, bool grant, CancellationToken ct);
}