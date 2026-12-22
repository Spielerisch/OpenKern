using System.Text.Json;

namespace OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;

internal interface IDefinitionVersions
{
    void Initialize(Guid workspaceId);
    Task<ActiveDefinition?> GetAuthorizedAsync(Guid workspaceId, string action, CancellationToken ct);
    Task ActivateInitialAsync(Guid workspaceId, JsonElement definition, CancellationToken ct);
    Task<JsonElement> GetVersionAsync(Guid workspaceId, int version, CancellationToken ct);
    Task<int> ActivateNextAsync(Guid workspaceId, int currentVersion, JsonElement definition, CancellationToken ct);
}