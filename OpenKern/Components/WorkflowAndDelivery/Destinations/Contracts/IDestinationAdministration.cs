namespace OpenKern.Components.WorkflowAndDelivery.Destinations.Contracts;

public interface IDestinationAdministration
{
    Task<IReadOnlyList<BoundDestination>> ListAsync(Guid workspaceId, CancellationToken ct);
    Task<IReadOnlyList<DestinationConnection>> ConnectionsAsync(Guid workspaceId, CancellationToken ct);
    Task<DestinationConnection> SaveAsync(Guid workspaceId, SaveConnection input, CancellationToken ct);
    Task ResetAsync(Guid workspaceId, ResetConnection input, CancellationToken ct);
    Task<BoundDestination> BindAsync(Guid workspaceId, BindDestination binding, CancellationToken ct);
}