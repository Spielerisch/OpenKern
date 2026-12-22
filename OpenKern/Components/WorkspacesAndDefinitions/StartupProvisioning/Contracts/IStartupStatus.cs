namespace OpenKern.Components.WorkspacesAndDefinitions.StartupProvisioning.Contracts;

public sealed record StartupProposal(Guid WorkspaceId, Guid ProposalId);

public interface IStartupStatus
{
    Task<StartupProposal> ReadAsync(Guid workspaceId, CancellationToken ct);
}