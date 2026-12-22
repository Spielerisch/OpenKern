using Microsoft.EntityFrameworkCore;
using OpenKern.Components.WorkflowAndDelivery.NotificationDelivery.Contracts;
using OpenKern.Components.WorkflowAndDelivery.NotificationDelivery.Data;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.WorkflowAndDelivery.NotificationDelivery.DataAccess;

internal sealed class NotificationOutbox(OpenKernDbContext db, TimeProvider clock) : INotificationOutbox
{
    public Task DeleteDocumentAsync(Guid workspaceId, Guid documentId, CancellationToken ct)
    {
        return db.Set<RevisionNotification>().Where(n => n.WorkspaceId == workspaceId && n.DocumentId == documentId)
            .ExecuteDeleteAsync(ct);
    }

    public Task RebindAsync(Guid workspaceId, string name, CancellationToken ct)
    {
        return db.Set<RevisionNotification>().Where(n => n.WorkspaceId == workspaceId && n.Destination == name &&
                                                         n.AcknowledgedAt == null && n.SkippedAt == null)
            .ExecuteUpdateAsync(change => change.SetProperty(n => n.LeaseId, (Guid?)null)
                .SetProperty(n => n.LastFailedAt, (DateTimeOffset?)null)
                .SetProperty(n => n.AvailableAt, clock.GetUtcNow()), ct);
    }

    public void Enqueue(Guid workspaceId, Guid documentId, long revision, IReadOnlyList<string> destinations)
    {
        foreach (var destination in destinations)
            db.Add(new RevisionNotification
            {
                Id = Guid.NewGuid(), WorkspaceId = workspaceId, DocumentId = documentId,
                Revision = revision, Destination = destination, AvailableAt = clock.GetUtcNow()
            });
    }
}