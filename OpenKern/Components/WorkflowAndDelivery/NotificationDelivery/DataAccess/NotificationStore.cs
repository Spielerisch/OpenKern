using Microsoft.EntityFrameworkCore;
using OpenKern.Components.WorkflowAndDelivery.NotificationDelivery.Data;
using OpenKern.Components.WorkflowAndDelivery.Workflows.Contracts;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.WorkflowAndDelivery.NotificationDelivery.DataAccess;

internal interface INotificationStore
{
    Task<DeliveryClaim> ClaimOrScheduleAsync(DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken ct);
    Task AcknowledgeAsync(LeasedDelivery delivery, DateTimeOffset now, CancellationToken ct);
    Task RescheduleAsync(LeasedDelivery delivery, DateTimeOffset next, DateTimeOffset? failedAt, CancellationToken ct);
    Task<List<RevisionNotification>> ListAsync(Guid workspaceId, Guid? after, bool failedOnly, CancellationToken ct);
    Task<RevisionNotification?> LockAsync(Guid workspaceId, Guid deliveryId, CancellationToken ct);
}

internal sealed class NotificationStore(OpenKernDbContext db) : INotificationStore
{
    public async Task<DeliveryClaim> ClaimOrScheduleAsync(DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken ct)
    {
        var pending = db.Read<RevisionNotification>().Where(n => n.AcknowledgedAt == null && n.SkippedAt == null);
        var row = await pending.Where(n => !pending.Any(earlier =>
                earlier.WorkspaceId == n.WorkspaceId && earlier.DocumentId == n.DocumentId &&
                earlier.Destination == n.Destination && earlier.Revision < n.Revision))
            .OrderBy(n => n.AvailableAt).ThenBy(n => n.Id).FirstOrDefaultAsync(ct);
        if (row is null) return default;
        if (row.AvailableAt > now) return new(null, row.AvailableAt);
        var lease = Guid.NewGuid();
        var changed = await db.Set<RevisionNotification>().Where(n =>
                n.Id == row.Id && n.AvailableAt <= now && n.AcknowledgedAt == null && n.SkippedAt == null)
            .ExecuteUpdateAsync(update => update.SetProperty(n => n.AvailableAt, leaseUntil)
                .SetProperty(n => n.LeaseId, lease), ct);
        return changed == 1
            ? new(new LeasedDelivery(row.Id, lease, row.WorkspaceId, row.Destination, row.DocumentId, row.Revision), null)
            : new(null, now);
    }

    private IQueryable<RevisionNotification> Leased(LeasedDelivery delivery) =>
        db.Set<RevisionNotification>().Where(n => n.Id == delivery.Id && n.LeaseId == delivery.LeaseId);

    public Task AcknowledgeAsync(LeasedDelivery delivery, DateTimeOffset now, CancellationToken ct) =>
        Leased(delivery).ExecuteUpdateAsync(update => update.SetProperty(n => n.AcknowledgedAt, now)
            .SetProperty(n => n.LeaseId, (Guid?)null), ct);

    public Task RescheduleAsync(LeasedDelivery delivery, DateTimeOffset next, DateTimeOffset? failedAt,
        CancellationToken ct) =>
        Leased(delivery).ExecuteUpdateAsync(update => update.SetProperty(n => n.AvailableAt, next)
            .SetProperty(n => n.LastFailedAt, failedAt)
            .SetProperty(n => n.LeaseId, (Guid?)null), ct);

    public Task<List<RevisionNotification>> ListAsync(Guid workspaceId, Guid? after, bool failedOnly, CancellationToken ct)
    {
        var query = db.Read<RevisionNotification>().Where(n => n.WorkspaceId == workspaceId);
        if (after.HasValue) query = query.Where(n => n.Id.CompareTo(after.Value) > 0);
        if (failedOnly)
            query = query.Where(n => n.LastFailedAt != null && n.AcknowledgedAt == null && n.SkippedAt == null);
        return query.OrderBy(n => n.Id).Take(100).ToListAsync(ct);
    }

    public Task<RevisionNotification?> LockAsync(Guid workspaceId, Guid deliveryId, CancellationToken ct) =>
        db.Set<RevisionNotification>().FromSqlInterpolated($"""
            SELECT * FROM revision_notifications WHERE workspace_id={workspaceId} AND id={deliveryId} FOR UPDATE
            """).SingleOrDefaultAsync(ct);
}
