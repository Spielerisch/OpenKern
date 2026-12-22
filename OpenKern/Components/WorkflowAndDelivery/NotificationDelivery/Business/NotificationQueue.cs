using OpenKern.Components.WorkflowAndDelivery.Destinations.Contracts;
using OpenKern.Components.WorkflowAndDelivery.NotificationDelivery.DataAccess;
using OpenKern.Components.WorkflowAndDelivery.Workflows.Contracts;

namespace OpenKern.Components.WorkflowAndDelivery.NotificationDelivery.Business;

internal sealed class NotificationQueue(INotificationStore store, TimeProvider clock, IDeliveryDestinations destinations)
    : INotificationDeliveryQueue
{
    public Task<DeliveryClaim> ClaimOrScheduleAsync(DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken ct) =>
        store.ClaimOrScheduleAsync(now, leaseUntil, ct);

    public async Task FinishAsync(LeasedDelivery delivery, bool accepted, string? reason, CancellationToken ct)
    {
        var current = await destinations.ResolveAsync(delivery.WorkspaceId, delivery.Destination, ct);
        var now = clock.GetUtcNow();
        if (delivery.SentTo?.Matches(current) != true)
            await store.RescheduleAsync(delivery, now, null, ct);
        else
            await store.AcknowledgeAsync(delivery, now, ct);
    }

    public async Task RetryAsync(LeasedDelivery delivery, DateTimeOffset next, CancellationToken ct)
    {
        var current = await destinations.ResolveAsync(delivery.WorkspaceId, delivery.Destination, ct);
        var changed = delivery.SentTo is null ? current is not null : !delivery.SentTo.Matches(current);
        var now = clock.GetUtcNow();
        await store.RescheduleAsync(delivery, changed ? now : next, changed ? null : now, ct);
    }
}