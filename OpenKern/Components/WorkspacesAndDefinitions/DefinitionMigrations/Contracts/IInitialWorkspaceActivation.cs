using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionMigrations.Contracts;

internal interface IInitialWorkspaceActivation
{
    Task<WorkspaceActivated> ActivateInitialAsync(Guid workspaceId, Guid proposalId, JsonElement definition,
        ActorIdentity? installationActor, CancellationToken ct);
}