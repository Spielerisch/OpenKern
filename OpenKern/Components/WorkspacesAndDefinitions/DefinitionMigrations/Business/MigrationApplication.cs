using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.RoleAssignments.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentValidation.Contracts;
using OpenKern.Components.WorkflowAndDelivery.Destinations.Contracts;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionMigrations.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionMigrations.Business;

internal sealed class MigrationApplication(SerializableWrite transaction) : IMigrationApplication
{
    public Task<WorkspaceActivated> ApplyAsync(Guid workspaceId, Guid proposalId, bool hasMappings,
        CancellationToken ct)
    {
        return ApplyAsync(workspaceId, proposalId, hasMappings ? [default] : null, ct);
    }

    public Task<WorkspaceActivated> ApplyAsync(Guid workspaceId, Guid proposalId, JsonElement[]? mappings,
        CancellationToken ct)
    {
        return transaction.RunAsync<InitialDefinitionActivation, WorkspaceActivated>(
            (operation, token) => operation.ApplyAsync(workspaceId, proposalId, mappings, token), ct,
            true);
    }
}

internal sealed class InitialDefinitionActivation(
    IDefinitionVersions versions,
    IProposalStore proposals,
    IDestinationBindings destinations,
    IWorkspaceHistoryWriter history,
    IWorkspaceAccess access,
    IProposalAssessment assessment,
    IMigrationDocuments documents,
    ITransitionAttempts attempts,
    IRetiredFields retiredFields,
    IRoleAssignmentStore assignments,
    IHttpContextAccessor http) : IInitialWorkspaceActivation
{
    public async Task<WorkspaceActivated> ActivateInitialAsync(Guid workspaceId, Guid proposalId,
        JsonElement definition,
        ActorIdentity? installationActor, CancellationToken ct)
    {
        if (!access.HasBootstrapAdmin(definition))
            throw new WorkspaceProblemException(409, "missing_admin_mapping",
                "Map a claim to roles that together grant manageRoles and assignRoles before applying.");
        if ((await destinations.GetMissingAsync(workspaceId, definition, ct)).Count > 0)
            throw new WorkspaceProblemException(409, "proposal_blocked",
                "Bind the proposal's missing destinations before applying.");

        await versions.ActivateInitialAsync(workspaceId, definition, ct);
        await proposals.MarkAppliedAsync(workspaceId, proposalId, 1, ct);
        if (installationActor is null) history.RecordActivation(workspaceId, proposalId, 1);
        else history.RecordProvisioning(workspaceId, proposalId, 1, installationActor, true);
        return new WorkspaceActivated(workspaceId, 1);
    }

    public async Task<WorkspaceActivated> ApplyAsync(Guid workspaceId, Guid proposalId, JsonElement[]? input,
        CancellationToken ct)
    {
        var active = await versions.GetAuthorizedAsync(workspaceId, "applyMigration", ct);
        var candidate = await proposals.GetAsync(workspaceId, proposalId, ct);
        ProposalRevision.Check(http, candidate, active?.Version);
        if (candidate.AppliedVersion is not null)
            throw new WorkspaceProblemException(409, "proposal_applied", "The proposal has already been applied.");
        if (active is not null)
            return await ApplyMigrationAsync(workspaceId, active, candidate, input, ct);
        if (input is { Length: > 0 })
            throw new WorkspaceProblemException(422, "invalid_mappings",
                "Initial activation requires an empty mappings list.");
        return await ActivateInitialAsync(workspaceId, proposalId, candidate.Definition, null, ct);
    }

    private async Task<WorkspaceActivated> ApplyMigrationAsync(Guid workspaceId, ActiveDefinition live,
        ProposalCandidate candidate, JsonElement[]? input, CancellationToken ct)
    {
        var mappings = candidate.Mappings;
        if (input is not null)
        {
            var supplied = StateMappings.Parse(input);
            if (candidate.PreviousMappings.Length > 0 || mappings.Length != supplied.Length ||
                !mappings.ToHashSet().SetEquals(supplied))
                throw new WorkspaceProblemException(409, "mappings_not_reviewed",
                    "Save the mappings and review the updated proposal before applying.");
        }

        var preview = await assessment.InspectAsync(workspaceId, live, candidate, mappings, true, ct);
        await assessment.RequireChangeRightsAsync(workspaceId, live.Definition, preview.Definition, ct);
        if (!preview.Ready)
        {
            var failures = preview.Diagnostics.Where(d =>
                d.Code is not ("state_mapped" or "field_backfilled" or "archive_read_changed")).ToArray();
            throw new WorkspaceProblemException(409, "proposal_blocked", "Proposal is blocked")
                { Diagnostics = failures.Length == 0 ? null : failures };
        }

        var actor = new ActorIdentity(access.Issuer, access.Subject);
        var current = live.Definition.Deserialize<WorkspaceDefinition>(JsonSerializerOptions.Web)!;
        var next = preview.Definition.Deserialize<WorkspaceDefinition>(JsonSerializerOptions.Web)!;
        await attempts.CancelObsoleteAsync(workspaceId, current, next, mappings, actor, ct);
        await documents.ApplyAsync(workspaceId, next, mappings, candidate.Backfills, actor, ct);
        var version = await versions.ActivateNextAsync(workspaceId, live.Version, preview.Definition, ct);
        foreach (var assignment in preview.AffectedAssignments)
            if (await assignments.SetAsync(workspaceId, assignment, false, ct))
                history.RecordRoleAssignment(workspaceId, version, assignment, false, candidate.Id);
        foreach (var (typeId, fieldId) in preview.RetiringFields)
        {
            var field = current.DocumentTypes[typeId].Fields[fieldId];
            retiredFields.Add(workspaceId,
                new RetiredFieldInfo(typeId, fieldId, field.Label, field.ReadRoles.ToArray(), field.TargetType, version,
                    null)
                {
                    OnTargetDelete = field.OnTargetDelete, ShowRestrictedIds = field.ShowRestrictedIds,
                    ReadStates = field.ReadStates.ToArray()
                });
            history.RecordFieldAction(workspaceId, version, typeId, fieldId, "field_retired", candidate.Id);
        }

        await proposals.MarkAppliedAsync(workspaceId, candidate.Id, version, ct);
        history.RecordActivation(workspaceId, candidate.Id, version);
        if (!JsonElement.DeepEquals(live.Definition.GetProperty("roles"), preview.Definition.GetProperty("roles")))
            history.RecordRoleChange(workspaceId, candidate.Id, version, false);
        if (!JsonElement.DeepEquals(live.Definition.GetProperty("claimMappings"),
                preview.Definition.GetProperty("claimMappings")))
            history.RecordRoleChange(workspaceId, candidate.Id, version, true);
        return new WorkspaceActivated(workspaceId, version);
    }
}
