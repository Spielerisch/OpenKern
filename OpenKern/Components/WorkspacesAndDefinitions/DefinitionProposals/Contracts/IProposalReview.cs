namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;

public interface IProposalReview
{
    Task<PendingProposal[]> ListAsync(Guid workspaceId, CancellationToken ct);
    Task<ProposalPreview> InspectAsync(Guid workspaceId, Guid proposalId, CancellationToken ct);
}