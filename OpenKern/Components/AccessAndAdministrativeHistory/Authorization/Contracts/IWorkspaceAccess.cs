using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.RoleAssignments.Contracts;

namespace OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;

public interface IWorkspaceAccess
{
    string Issuer { get; }
    string Subject { get; }
    bool CanCreate { get; }
    bool CanManageConnections { get; }
    bool CanManageTheme { get; }
    bool CanRecover { get; }

    Task<bool> HasWorkspaceActionAsync(Guid workspaceId, JsonElement activeDefinition, string action,
        CancellationToken ct);

    Task<bool> CanRevokeAssignmentAsync(Guid workspaceId, JsonElement live, RoleAssignment assignment,
        CancellationToken ct);

    bool HasBootstrapAdmin(JsonElement candidate);
    Task<bool> CanPreserveAdminAsync(Guid workspaceId, JsonElement live, JsonElement candidate, CancellationToken ct);
}