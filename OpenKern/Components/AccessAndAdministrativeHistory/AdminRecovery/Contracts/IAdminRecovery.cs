using System.Text.Json.Serialization;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.AccessAndAdministrativeHistory.AdminRecovery.Contracts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RepairAdminMapping(
    [property: JsonRequired] int ExpectedVersion,
    string Claim,
    string Value,
    string? PreviousClaim = null,
    string? PreviousValue = null);

public sealed record RecoveredAdminMapping(Guid WorkspaceId, int Version, string RoleId);

public sealed record AdminRecoveryStatus(
    Guid WorkspaceId,
    int Version,
    IReadOnlyList<ClaimMapping> AdministrativeMappings);

public interface IAdminRecovery
{
    Task<AdminRecoveryStatus> InspectAsync(Guid workspaceId, CancellationToken ct);
    Task<RecoveredAdminMapping> RepairAsync(Guid workspaceId, RepairAdminMapping request, CancellationToken ct);
}