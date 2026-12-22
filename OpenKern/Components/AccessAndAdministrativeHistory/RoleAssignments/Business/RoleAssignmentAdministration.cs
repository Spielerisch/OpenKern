using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.RoleAssignments.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.AccessAndAdministrativeHistory.RoleAssignments.Business;

internal sealed class RoleAssignmentAdministration(SerializableWrite writes) : IRoleAssignments
{
    public Task<IReadOnlyList<RoleAssignment>> ListAsync(Guid workspaceId, CancellationToken ct)
    {
        return writes.RunAsync<RoleAssignmentCommands, IReadOnlyList<RoleAssignment>>((command, token) =>
            command.ListAsync(workspaceId, token), ct);
    }

    public Task SetAsync(Guid workspaceId, RoleAssignment assignment, bool grant, CancellationToken ct)
    {
        return writes.RunAsync<RoleAssignmentCommands, bool>(
            (command, token) => command.SetAsync(workspaceId, assignment, grant, token), ct);
    }
}

internal sealed class RoleAssignmentCommands(
    IRoleAssignmentStore store,
    IDefinitionVersions versions,
    IWorkspaceAccess access,
    IWorkspaceHistoryWriter history)
{
    public async Task<IReadOnlyList<RoleAssignment>> ListAsync(Guid workspaceId, CancellationToken ct)
    {
        await RequireAssignmentRightAsync(workspaceId, ct);
        return await store.ListAsync(workspaceId, ct);
    }

    public async Task<bool> SetAsync(Guid workspaceId, RoleAssignment assignment, bool grant, CancellationToken ct)
    {
        var live = await RequireAssignmentRightAsync(workspaceId, ct);
        if (assignment.Issuer != access.Issuer || string.IsNullOrWhiteSpace(assignment.Subject) ||
            assignment.Subject.Contains('\0') ||
            !live.Definition.GetProperty("roles").TryGetProperty(assignment.RoleId, out _))
            throw new WorkspaceProblemException(422, "invalid_assignment",
                "Supply a trusted issuer, a subject, and an active role.");
        if (!grant && !await access.CanRevokeAssignmentAsync(workspaceId, live.Definition, assignment, ct))
            throw new WorkspaceProblemException(409, "last_administrator",
                "A verified human must retain management and assignment rights.");
        var changed = await store.SetAsync(workspaceId, assignment, grant, ct);
        if (changed) history.RecordRoleAssignment(workspaceId, live.Version, assignment, grant);
        return changed;
    }

    private async Task<ActiveDefinition> RequireAssignmentRightAsync(Guid workspaceId, CancellationToken ct)
    {
        return await versions.GetAuthorizedAsync(workspaceId, "assignRoles", ct)
               ?? throw new WorkspaceProblemException(409, "definition_inactive", "Activate the workspace first.");
    }
}