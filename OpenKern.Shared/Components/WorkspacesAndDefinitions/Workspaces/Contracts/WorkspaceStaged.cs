namespace OpenKern.Components.WorkspacesAndDefinitions.Workspaces.Contracts;

public sealed record WorkspaceStaged(Guid WorkspaceId, Guid ProposalId, int? ActiveVersion);