using System.Text.Json;
using OpenKern.Components.WorkflowAndDelivery.Destinations.Contracts;
using OpenKern.Components.WorkflowAndDelivery.Destinations.DataAccess;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.WorkflowAndDelivery.Destinations.Business;

internal sealed class DestinationBindings(IDestinationStore store, DestinationCatalog catalog) : IDestinationBindings
{
    public async Task<IReadOnlyList<string>> GetMissingAsync(Guid workspaceId, JsonElement definition,
        CancellationToken ct)
    {
        var candidate = definition.Deserialize<WorkspaceDefinition>(JsonSerializerOptions.Web)!;
        var required = candidate.DocumentTypes.Values
            .Where(type => type.Workflow is not null)
            .SelectMany(type => type.Workflow!.Transitions.Values)
            .SelectMany(transition => transition.Checks.Concat(transition.Notifications))
            .Concat(candidate.DocumentTypes.Values.SelectMany(type => type.CreationNotifications))
            .Distinct(StringComparer.Ordinal).ToArray();
        if (required.Length == 0) return [];
        var bindings = await store.ListAsync(workspaceId, ct, required);
        return required.Where(name => catalog.Effective(workspaceId, name, bindings.GetValueOrDefault(name)) is null)
            .Order(StringComparer.Ordinal).ToArray();
    }
}