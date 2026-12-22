using System.Text.Json;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionMigrations.Contracts;

public interface IMigrationApplication
{
    Task<WorkspaceActivated> ApplyAsync(Guid workspaceId, Guid proposalId, bool hasMappings, CancellationToken ct);

    Task<WorkspaceActivated> ApplyAsync(Guid workspaceId, Guid proposalId, JsonElement[]? mappings,
        CancellationToken ct);
}