namespace OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;

internal interface IRecoveryDefinition
{
    Task<ActiveDefinition> ForInstallationOperatorAsync(Guid workspaceId, CancellationToken ct);
}