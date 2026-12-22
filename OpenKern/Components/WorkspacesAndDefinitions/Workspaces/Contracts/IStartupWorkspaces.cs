using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.WorkspacesAndDefinitions.Workspaces.Contracts;

// The installation supplies a stable ID so destination bindings can be configured before first activation.
internal interface IStartupWorkspaces
{
    Task<bool> ExistsAsync(Guid workspaceId, CancellationToken ct);
    WorkspaceStaged StageInitial(Guid workspaceId, ValidatedDefinition candidate, ActorIdentity actor);
}