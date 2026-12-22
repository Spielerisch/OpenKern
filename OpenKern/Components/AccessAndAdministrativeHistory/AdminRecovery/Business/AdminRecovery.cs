using System.Text.Json;
using System.Text.Json.Nodes;
using OpenKern.Components.AccessAndAdministrativeHistory.AdminRecovery.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.AccessAndAdministrativeHistory.AdminRecovery.Business;

internal sealed class AdminRecovery(SerializableWrite writes) : IAdminRecovery
{
    public Task<AdminRecoveryStatus> InspectAsync(Guid workspaceId, CancellationToken ct)
    {
        return writes.RunAsync<AdminMappingRepair, AdminRecoveryStatus>(
            (command, token) => command.InspectAsync(workspaceId, token), ct);
    }

    public Task<RecoveredAdminMapping> RepairAsync(Guid workspaceId, RepairAdminMapping request, CancellationToken ct)
    {
        return writes.RunAsync<AdminMappingRepair, RecoveredAdminMapping>(
            (command, token) => command.RepairAsync(workspaceId, request, token), ct);
    }
}

internal sealed class AdminMappingRepair(
    IRecoveryDefinition recovery,
    IDefinitionVersions versions,
    IWorkspaceHistoryWriter history,
    IDefinitionValidator validator)
{
    public async Task<AdminRecoveryStatus> InspectAsync(Guid workspaceId, CancellationToken ct)
    {
        var live = await recovery.ForInstallationOperatorAsync(workspaceId, ct);
        var definition = live.Definition.Deserialize<WorkspaceDefinition>(JsonSerializerOptions.Web)!;
        return new AdminRecoveryStatus(workspaceId, live.Version, definition.ClaimMappings
            .Where(m => definition.Roles[m.Role].WorkspaceActions.Any(a => a is "manageRoles" or "assignRoles"))
            .ToArray());
    }

    public async Task<RecoveredAdminMapping> RepairAsync(Guid workspaceId, RepairAdminMapping request,
        CancellationToken ct)
    {
        var live = await recovery.ForInstallationOperatorAsync(workspaceId, ct);
        if (request.ExpectedVersion != live.Version)
            throw new WorkspaceProblemException(409, "definition_changed",
                "The active definition version has changed.");
        if (string.IsNullOrWhiteSpace(request.Claim) || string.IsNullOrWhiteSpace(request.Value) ||
            ((request.PreviousClaim is not null || request.PreviousValue is not null) &&
             (string.IsNullOrWhiteSpace(request.PreviousClaim) || string.IsNullOrWhiteSpace(request.PreviousValue))))
            throw new WorkspaceProblemException(422, "invalid_recovery_mapping",
                "Supply a claim and value for each binding.");

        var candidate = JsonNode.Parse(live.Definition.GetRawText())!;
        var mappings = candidate["claimMappings"]!.AsArray();
        if (request.PreviousClaim is not null)
        {
            var definition = live.Definition.Deserialize<WorkspaceDefinition>(JsonSerializerOptions.Web)!;
            var obsolete = mappings.Where(m => (string?)m!["claim"] == request.PreviousClaim &&
                                               (string?)m["value"] == request.PreviousValue
                                               && definition.Roles[(string)m["role"]!].WorkspaceActions
                                                   .Any(a => a is "manageRoles" or "assignRoles")).ToArray();
            if (obsolete.Length == 0)
                throw new WorkspaceProblemException(422, "invalid_recovery_mapping",
                    "The specified previous binding carries no administrative rights.");
            foreach (var mapping in obsolete) mappings.Remove(mapping);
        }

        // A user-defined Admin role can carry business permissions. A fresh role avoids transferring those rights.
        var roleId = "recovered-admin-" + Guid.NewGuid().ToString("N");
        candidate["roles"]![roleId] = new JsonObject
        {
            ["workspaceActions"] = new JsonArray("manageRoles", "assignRoles", "readDefinition", "editDefinition",
                "applyMigration")
        };
        mappings.Add(new JsonObject { ["claim"] = request.Claim, ["value"] = request.Value, ["role"] = roleId });
        var validated = validator.Validate(JsonSerializer.SerializeToElement(candidate));
        if (validated.Definition is null)
            throw new WorkspaceProblemException(422, "invalid_recovery_mapping", "The repaired definition is invalid.")
                { Errors = validated.Issues };
        var version = await versions.ActivateNextAsync(workspaceId, live.Version, validated.Definition.Original, ct);
        history.RecordRecovery(workspaceId, version, roleId);
        return new RecoveredAdminMapping(workspaceId, version, roleId);
    }
}