using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.RelationshipRules.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Business;

internal sealed class ProposalReview(SerializableWrite transactions) : IProposalReview, IProposalEdits
{
    public Task<DefinitionChangePreview> PreviewAsync(Guid workspaceId, JsonElement definition, int? baseVersion,
        CancellationToken ct)
    {
        return transactions.RunAsync<ProposalCommands, DefinitionChangePreview>((command, token) =>
            command.PreviewAsync(workspaceId, definition, baseVersion, token), ct);
    }

    public Task<ProposalStaged> StageStrictAsync(Guid workspaceId, JsonElement definition, int? baseVersion,
        CancellationToken ct)
    {
        return transactions.RunAsync<ProposalCommands, ProposalStaged>((command, token) =>
            command.StageStrictAsync(workspaceId, definition, baseVersion, token), ct);
    }

    public Task<ProposalStaged> StageAsync(Guid workspaceId, JsonElement definition, int? baseVersion,
        CancellationToken ct)
    {
        return transactions.RunAsync<ProposalCommands, ProposalStaged>((command, token) =>
            command.StageAsync(workspaceId, null, definition, baseVersion, token), ct);
    }

    public Task<ProposalStaged> ReplaceAsync(Guid workspaceId, Guid proposalId, JsonElement definition,
        CancellationToken ct)
    {
        return transactions.RunAsync<ProposalCommands, ProposalStaged>((command, token) =>
            command.StageAsync(workspaceId, proposalId, definition, null, token), ct);
    }

    public Task SetBackfillAsync(Guid workspaceId, Guid proposalId, FieldBackfill backfill, CancellationToken ct)
    {
        return transactions.RunAsync<ProposalCommands, bool>((command, token) =>
            command.SetBackfillAsync(workspaceId, proposalId, backfill, token), ct);
    }

    public Task SetMappingsAsync(Guid workspaceId, Guid proposalId, JsonElement[] mappings, CancellationToken ct)
    {
        return transactions.RunAsync<ProposalCommands, bool>((command, token) =>
            command.SetMappingsAsync(workspaceId, proposalId, mappings, token), ct);
    }

    public Task<PendingProposal[]> ListAsync(Guid workspaceId, CancellationToken ct)
    {
        return transactions.RunAsync<ProposalCommands, PendingProposal[]>(
            (command, token) => command.ListAsync(workspaceId, token), ct);
    }

    public Task<ProposalPreview> InspectAsync(Guid workspaceId, Guid proposalId, CancellationToken ct)
    {
        return transactions.RunAsync<ProposalCommands, ProposalPreview>((command, token) =>
            command.InspectAsync(workspaceId, proposalId, token), ct);
    }
}

internal sealed class ProposalCommands(
    IDefinitionVersions versions,
    IProposalStore proposals,
    IDefinitionValidator validator,
    IProposalAssessment assessment,
    IDocumentAccess documentAccess,
    IHttpContextAccessor http)
{
    public async Task<PendingProposal[]> ListAsync(Guid workspaceId, CancellationToken ct)
    {
        await versions.GetAuthorizedAsync(workspaceId, "readDefinition", ct);
        return await proposals.PendingListAsync(workspaceId, ct);
    }

    public async Task<ProposalPreview> InspectAsync(Guid workspaceId, Guid proposalId, CancellationToken ct)
    {
        var live = await versions.GetAuthorizedAsync(workspaceId, "readDefinition", ct);
        var candidate = await proposals.GetAsync(workspaceId, proposalId, ct);
        return await assessment.InspectAsync(workspaceId, live, candidate, candidate.Mappings, false, ct);
    }

    public async Task<DefinitionChangePreview> PreviewAsync(Guid workspaceId, JsonElement definition, int? baseVersion,
        CancellationToken ct)
    {
        var (live, candidate) = await StrictCandidateAsync(workspaceId, definition, baseVersion, ct);
        var review = await assessment.InspectAsync(workspaceId, live, candidate, [], false, ct);
        return new DefinitionChangePreview(live.Version, review.Ready, review.HasAdminMapping,
            review.MissingDestinations, review.RetiringFields, review.DefinitionIssues,
            review.Diagnostics.Take(25).ToArray(), review.Diagnostics.Count);
    }

    public async Task<ProposalStaged> StageStrictAsync(Guid workspaceId, JsonElement definition, int? baseVersion,
        CancellationToken ct)
    {
        var (live, candidate) = await StrictCandidateAsync(workspaceId, definition, baseVersion, ct);
        var id = proposals.Stage(workspaceId, live.Version, candidate.Definition);
        return new ProposalStaged(workspaceId, id, live.Version);
    }

    private async Task<(ActiveDefinition Live, ProposalCandidate Candidate)> StrictCandidateAsync(Guid workspaceId,
        JsonElement definition, int? baseVersion, CancellationToken ct)
    {
        var live = await RequireActiveAsync(workspaceId, ct);
        await versions.GetAuthorizedAsync(workspaceId, "readDefinition", ct);
        if (baseVersion is null)
            throw new WorkspaceProblemException(400, "base_version_required", "Supply the active baseVersion.");
        if (baseVersion != live.Version)
            throw new WorkspaceProblemException(409, "definition_changed", "Reload the active definition and review the change.");
        var candidate = Validate(definition);
        await assessment.RequireChangeRightsAsync(workspaceId, live.Definition, candidate, ct, preservePermissions: true);
        return (live, new ProposalCandidate(Guid.Empty, live.Version, null, candidate, null));
    }

    private JsonElement Validate(JsonElement definition)
    {
        var validation = validator.Validate(definition);
        return validation.Definition?.Original ??
            throw new WorkspaceProblemException(422, "invalid_definition", "Invalid workspace definition.")
                { Errors = validation.Issues };
    }

    public async Task<ProposalStaged> StageAsync(Guid workspaceId, Guid? proposalId, JsonElement definition,
        int? baseVersion, CancellationToken ct)
    {
        var live = await versions.GetAuthorizedAsync(workspaceId, "editDefinition", ct);
        if (live is null && proposalId is null)
            throw new WorkspaceProblemException(409, "definition_inactive",
                "Edit the initial proposal before activation.");
        if (proposalId is { } id)
            ProposalRevision.Check(http, await proposals.GetAsync(workspaceId, id, ct), live?.Version);
        var candidate = Validate(definition);
        if (live is null)
        {
            var initial = proposalId!.Value;
            await proposals.ReplaceAsync(workspaceId, initial, null, candidate, ct);
            return new ProposalStaged(workspaceId, initial, null);
        }

        var version = baseVersion ?? live.Version;
        var submitted = new ProposalCandidate(Guid.Empty, version, null, candidate, null);
        if (version == live.Version)
        {
            await assessment.RequireChangeRightsAsync(workspaceId, live.Definition, submitted.Definition, ct);
        }
        else
        {
            var effective = await assessment.ResolveAsync(workspaceId, live, submitted, ct);
            await assessment.RequireChangeRightsAsync(workspaceId, live.Definition,
                effective.Rules is null ? submitted.Definition : effective.Definition, ct);
        }

        if (proposalId is { } existing)
            await proposals.ReplaceAsync(workspaceId, existing, version, submitted.Definition, ct);
        else
            proposalId = proposals.Stage(workspaceId, version, submitted.Definition);
        return new ProposalStaged(workspaceId, proposalId.Value, version);
    }

    public async Task<bool> SetBackfillAsync(Guid workspaceId, Guid proposalId, FieldBackfill input, CancellationToken ct)
    {
        var live = await RequireActiveAsync(workspaceId, ct);
        var candidate = await proposals.GetAsync(workspaceId, proposalId, ct);
        ProposalRevision.Check(http, candidate, live.Version);
        var rules = candidate.Backfills.Where(b => b.TypeId != input.TypeId || b.FieldId != input.FieldId).ToList();
        if (input.SourceFieldId is not null || input.Value.ValueKind != JsonValueKind.Null)
        {
            var effective = await assessment.ResolveAsync(workspaceId, live, candidate, ct);
            if (effective.Rules is null || effective.Issues.Count > 0)
                throw new WorkspaceProblemException(409, "proposal_conflict", "Resolve the proposed definition before saving a backfill.");
            var fill = BackfillRules.Normalize(live.Definition.Deserialize<WorkspaceDefinition>(JsonSerializerOptions.Web)!,
                effective.Rules, input);
            if (fill.SourceFieldId is null && effective.Rules.DocumentTypes[fill.TypeId].Fields[fill.FieldId].TargetType is { } target)
            {
                var actor = await documentAccess.ForCallerAsync(workspaceId, ct);
                if (ReferenceIds.Read(fill.Value).Any(id => !actor.CanReadDocument(target, id)))
                    throw new WorkspaceProblemException(403, "forbidden", "Select readable reference targets.");
            }
            rules.Add(fill);
        }
        await proposals.SaveBackfillsAsync(workspaceId, proposalId, rules.ToArray(), ct);
        return true;
    }

    public async Task<bool> SetMappingsAsync(Guid workspaceId, Guid proposalId, JsonElement[] input,
        CancellationToken ct)
    {
        var live = await RequireActiveAsync(workspaceId, ct);
        var candidate = await proposals.GetAsync(workspaceId, proposalId, ct);
        ProposalRevision.Check(http, candidate, live.Version);
        if (candidate.AppliedVersion.HasValue || candidate.BaseVersion is null)
            throw new WorkspaceProblemException(409, "proposal_applied", "Only pending migrations can be edited.");
        var effective = await assessment.ResolveAsync(workspaceId, live, candidate, ct);
        if (effective.Rules is null)
            throw new WorkspaceProblemException(409, "proposal_conflict",
                "Resolve the proposed definition before saving mappings.");
        var mappings = StateMappings.Parse(input);
        var issues = assessment.CheckMappings(
            live.Definition.Deserialize<WorkspaceDefinition>(JsonSerializerOptions.Web)!,
            effective.Rules, mappings);
        if (issues.Count > 0)
            throw new WorkspaceProblemException(422, "invalid_mappings", "The state mappings are invalid.")
                { Errors = issues };
        await proposals.SaveMappingsAsync(workspaceId, proposalId, mappings, ct);
        return true;
    }

    private async Task<ActiveDefinition> RequireActiveAsync(Guid workspaceId, CancellationToken ct)
    {
        return await versions.GetAuthorizedAsync(workspaceId, "editDefinition", ct)
               ?? throw new WorkspaceProblemException(409, "definition_inactive",
                   "The workspace has no active definition.");
    }
}
