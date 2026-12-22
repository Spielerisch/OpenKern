using System.Text.Json;

namespace OpenKern.Components.WorkspacesAndDefinitions.Configuration.DataAccess;

internal interface IDefinitionRepository
{
    void Initialize(Guid workspaceId);
    Task<WorkspaceDefinitionSnapshot?> GetAsync(Guid workspaceId, CancellationToken ct);
    Task ActivateInitialAsync(Guid workspaceId, JsonElement definition, CancellationToken ct);
    Task<JsonElement> GetVersionAsync(Guid workspaceId, int version, CancellationToken ct);
    Task<int> ActivateNextAsync(Guid workspaceId, int currentVersion, JsonElement definition, CancellationToken ct);
}

internal sealed record WorkspaceDefinitionSnapshot(
    string CreatorIssuer,
    string CreatorSubject,
    int? Version,
    JsonElement? Definition);