using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;

internal interface IDocumentDefinitionSource
{
    Task<WorkspaceDefinition> GetActiveRulesAsync(Guid workspaceId, CancellationToken ct);
    Task<int> GetActiveVersionAsync(Guid workspaceId, CancellationToken ct);
}