using OpenKern.Components.WorkflowAndDelivery.Destinations.Contracts;

namespace OpenKern.Components.WorkflowAndDelivery.Workflows.Contracts;

internal sealed record LeasedDelivery(
    Guid Id,
    Guid LeaseId,
    Guid WorkspaceId,
    string Destination,
    Guid DocumentId,
    long? Revision)
{
    internal DeliveryDestination? SentTo { get; init; }
}

internal readonly record struct DeliveryClaim(LeasedDelivery? Delivery, DateTimeOffset? NextAvailableAt);

internal interface IDeliveryQueue
{
    Task<DeliveryClaim> ClaimOrScheduleAsync(DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken ct);
    Task FinishAsync(LeasedDelivery delivery, bool accepted, string? reason, CancellationToken ct);
    Task RetryAsync(LeasedDelivery delivery, DateTimeOffset next, CancellationToken ct);
}

internal interface ICheckDeliveryQueue : IDeliveryQueue;

internal interface INotificationDeliveryQueue : IDeliveryQueue;