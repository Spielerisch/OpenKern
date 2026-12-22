namespace OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;

public interface IDefinitionReader
{
    Task<ActiveDefinition> ReadAsync(Guid workspaceId, CancellationToken ct);
    Task<ActiveWorkspaceLabels> ReadLabelsAsync(Guid workspaceId, string? language, CancellationToken ct);
}