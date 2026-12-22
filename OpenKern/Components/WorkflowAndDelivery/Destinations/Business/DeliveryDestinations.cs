using OpenKern.Components.WorkflowAndDelivery.Destinations.Contracts;
using OpenKern.Components.WorkflowAndDelivery.Destinations.DataAccess;

namespace OpenKern.Components.WorkflowAndDelivery.Destinations.Business;

internal sealed class DeliveryDestinations(IDestinationStore store, DestinationCatalog catalog) : IDeliveryDestinations
{
    public async Task<DeliveryDestination?> ResolveAsync(Guid workspaceId, string name, CancellationToken ct)
    {
        var binding = await store.FindAsync(workspaceId, name, ct);
        return catalog.Effective(workspaceId, name, binding);
    }
}