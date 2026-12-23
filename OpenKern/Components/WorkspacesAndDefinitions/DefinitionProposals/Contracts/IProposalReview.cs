using System.Text.Json;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;

public interface IProposalReview
{
    Task<PendingProposal[]> ListAsync(Guid workspaceId, CancellationToken ct);
    Task<ProposalPreview> InspectAsync(Guid workspaceId, Guid proposalId, CancellationToken ct);
    Task<DefinitionChangePreview> PreviewAsync(Guid workspaceId, JsonElement definition, int? baseVersion,
        CancellationToken ct);
}
