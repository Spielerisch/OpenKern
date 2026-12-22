namespace OpenKern.Components.AccessAndAdministrativeHistory.RoleAssignments.Data;

internal sealed class WorkspaceRoleAssignment
{
    public Guid WorkspaceId { get; init; }
    public required string Issuer { get; init; }
    public required string Subject { get; init; }
    public required string RoleId { get; init; }
}