using System.Text.Json;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;

internal interface IProposalAssessment
{
    Task<ProposalPreview> InspectAsync(Guid workspaceId, ActiveDefinition? live, ProposalCandidate proposal,
        IReadOnlyList<StateMapping> mappings, bool enforceWriteAccess, CancellationToken ct);

    Task<ResolvedDefinition> ResolveAsync(Guid workspaceId, ActiveDefinition live, ProposalCandidate proposal,
        CancellationToken ct);

    Task RequireChangeRightsAsync(Guid workspaceId, JsonElement live, JsonElement candidate, CancellationToken ct,
        bool preservePermissions = false);

    IReadOnlyList<DefinitionIssue> CheckMappings(WorkspaceDefinition live, WorkspaceDefinition candidate,
        IReadOnlyList<StateMapping> mappings);
}

internal sealed record ResolvedDefinition(
    JsonElement Definition,
    WorkspaceDefinition? Rules,
    List<DefinitionIssue> Issues);
