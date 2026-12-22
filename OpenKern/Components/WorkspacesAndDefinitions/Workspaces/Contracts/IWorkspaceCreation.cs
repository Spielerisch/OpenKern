using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.WorkspacesAndDefinitions.Workspaces.Contracts;

public interface IWorkspaceCreation
{
    Task<WorkspaceStaged> CreateAsync(ValidatedDefinition candidate, CancellationToken ct);
}