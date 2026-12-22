using System.Text.Json.Nodes;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

public interface IWorkspaceOpenApi
{
    Task<JsonObject> ReadAsync(Guid workspaceId, string workspacePath, CancellationToken ct);
}
