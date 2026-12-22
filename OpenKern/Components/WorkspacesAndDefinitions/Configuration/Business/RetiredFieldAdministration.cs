using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.WorkspacesAndDefinitions.Configuration.Business;

internal sealed class RetiredFieldAdministration(SerializableWrite writes)
    : IRetiredFieldAdministration
{
    public Task<IReadOnlyList<RetiredFieldInfo>> ListAsync(Guid workspaceId, CancellationToken ct)
    {
        return writes.RunAsync<RetiredFieldPolicyChanges, IReadOnlyList<RetiredFieldInfo>>((policies, token) =>
            policies.ListAsync(workspaceId, token), ct);
    }

    public Task<RetiredFieldInfo> ChangeAccessAsync(Guid workspaceId, string typeId, string fieldId,
        RetiredFieldAccess policy, CancellationToken ct)
    {
        return writes.RunAsync<RetiredFieldPolicyChanges, RetiredFieldInfo>((changes, token) =>
            changes.ApplyAsync(workspaceId, typeId, fieldId, policy, token), ct);
    }
}

internal sealed class RetiredFieldPolicyChanges(
    IDefinitionVersions definitions,
    IRetiredFields fields,
    IWorkspaceHistoryWriter history)
{
    public async Task<IReadOnlyList<RetiredFieldInfo>> ListAsync(Guid workspaceId, CancellationToken ct)
    {
        _ = await definitions.GetAuthorizedAsync(workspaceId, "readDefinition", ct)
            ?? throw new WorkspaceProblemException(409, "definition_inactive",
                "The workspace has no active definition.");
        return await fields.ListAsync(workspaceId, ct);
    }

    public async Task<RetiredFieldInfo> ApplyAsync(Guid workspaceId, string typeId, string fieldId,
        RetiredFieldAccess policy, CancellationToken ct)
    {
        var active = await definitions.GetAuthorizedAsync(workspaceId, "manageRoles", ct)
                     ?? throw new WorkspaceProblemException(409, "definition_inactive",
                         "The workspace has no active definition.");
        var field = await fields.FindAsync(workspaceId, typeId, fieldId, ct)
                    ?? throw new WorkspaceProblemException(404, "retired_field_not_found",
                        "The retired field was not found.");
        if (field.PurgedAt.HasValue)
            throw new WorkspaceProblemException(409, "field_purged", "The field has been purged.");
        if (policy.ReadRoles is null && policy.ReadStates is null && policy.ShowRestrictedIds is null)
            throw new WorkspaceProblemException(422, "empty_read_policy", "Supply at least one read-policy setting.");
        if (policy.ReadRoles is { } suppliedRoles)
        {
            var activeRoles = active.Definition.Deserialize<WorkspaceDefinition>(JsonSerializerOptions.Web)!.Roles;
            if (suppliedRoles.Except(activeRoles.Keys, StringComparer.Ordinal).Any() ||
                suppliedRoles.Distinct(StringComparer.Ordinal).Count() != suppliedRoles.Length)
                throw new WorkspaceProblemException(422, "invalid_read_roles",
                    "Supply a list of distinct roles in the active definition.");
        }

        if (policy.ShowRestrictedIds == true && field.TargetType is null)
            throw new WorkspaceProblemException(422, "invalid_reference_policy",
                "Restricted target IDs apply to reference fields.");
        if (policy.ReadStates is { Length: > 0 } supplied)
        {
            var known = await fields.KnownWorkflowStatesAsync(workspaceId, typeId, ct);
            if (supplied.Distinct(StringComparer.Ordinal).Count() != supplied.Length || supplied.Except(known).Any())
                throw new WorkspaceProblemException(422, "invalid_read_states",
                    "Supply distinct state IDs from this type's workspace definitions.");
        }

        var roles = policy.ReadRoles ?? field.ReadRoles;
        var states = policy.ReadStates ?? field.ReadStates;
        var showIds = policy.ShowRestrictedIds ?? field.ShowRestrictedIds;
        if (field.ReadRoles.ToHashSet(StringComparer.Ordinal).SetEquals(roles) &&
            field.ReadStates.ToHashSet(StringComparer.Ordinal).SetEquals(states) &&
            showIds == field.ShowRestrictedIds) return field;
        var updated = field with
        {
            ReadRoles = roles.Order(StringComparer.Ordinal).ToArray(),
            ReadStates = states.Order(StringComparer.Ordinal).ToArray(), ShowRestrictedIds = showIds
        };
        await fields.SetAccessAsync(workspaceId, typeId, fieldId, updated.ReadRoles, updated.ReadStates, showIds, ct);
        history.RecordRetiredAccess(workspaceId, active.Version, field, updated);
        return updated;
    }
}
