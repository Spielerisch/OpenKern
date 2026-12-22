namespace OpenKern.Components.WorkflowAndDelivery.NotificationDelivery.Contracts;

public interface IDeliveryOperations
{
    Task<IReadOnlyList<DeliveryStatus>> ListAsync(Guid workspaceId, Guid? after, bool failedOnly, CancellationToken ct);
    Task<DeliveryStatus> ChangeAsync(Guid workspaceId, Guid deliveryId, bool skip, string reason, CancellationToken ct);
}