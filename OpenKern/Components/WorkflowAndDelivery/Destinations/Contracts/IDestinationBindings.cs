using System.Text.Json;

namespace OpenKern.Components.WorkflowAndDelivery.Destinations.Contracts;

internal interface IDestinationBindings
{
    Task<IReadOnlyList<string>> GetMissingAsync(Guid workspaceId, JsonElement definition, CancellationToken ct);
}