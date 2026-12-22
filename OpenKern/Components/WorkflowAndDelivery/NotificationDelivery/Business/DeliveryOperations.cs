using OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.Contracts;
using OpenKern.Components.WorkflowAndDelivery.NotificationDelivery.Contracts;
using OpenKern.Components.WorkflowAndDelivery.NotificationDelivery.Data;
using OpenKern.Components.WorkflowAndDelivery.NotificationDelivery.DataAccess;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.WorkflowAndDelivery.NotificationDelivery.Business;

internal sealed class DeliveryOperations(SerializableWrite transaction) : IDeliveryOperations
{
    public Task<IReadOnlyList<DeliveryStatus>> ListAsync(Guid workspaceId, Guid? after, bool failedOnly,
        CancellationToken ct)
    {
        return transaction.RunAsync<DeliveryCommands, IReadOnlyList<DeliveryStatus>>(
            (op, token) => op.ListAsync(workspaceId, after, failedOnly, token), ct);
    }

    public Task<DeliveryStatus> ChangeAsync(Guid workspaceId, Guid deliveryId, bool skip, string reason,
        CancellationToken ct)
    {
        return transaction.RunAsync<DeliveryCommands, DeliveryStatus>((op, token) =>
            op.ChangeAsync(workspaceId, deliveryId, skip, reason, token), ct);
    }
}

internal sealed class DeliveryCommands(
    INotificationStore store,
    IDefinitionVersions versions,
    IWorkspaceHistoryWriter history,
    TimeProvider clock)
{
    private async Task<ActiveDefinition> AuthorizeAsync(Guid workspaceId, string action, CancellationToken ct)
    {
        return await versions.GetAuthorizedAsync(workspaceId, action, ct)
               ?? throw new WorkspaceProblemException(409, "definition_inactive",
                   "The workspace has no active definition.");
    }

    public async Task<IReadOnlyList<DeliveryStatus>> ListAsync(Guid workspaceId, Guid? after, bool failedOnly,
        CancellationToken ct)
    {
        await AuthorizeAsync(workspaceId, "readDeliveries", ct);
        var page = await store.ListAsync(workspaceId, after, failedOnly, ct);
        return page.Select(View).ToArray();
    }

    public async Task<DeliveryStatus> ChangeAsync(Guid workspaceId, Guid deliveryId, bool skip, string reason,
        CancellationToken ct)
    {
        var active = await AuthorizeAsync(workspaceId, skip ? "skipDeliveries" : "retryDeliveries", ct);
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 1024 || reason.Contains('\0'))
            throw new WorkspaceProblemException(422, "invalid_reason",
                "Supply an operational reason of up to 1,024 characters.");
        var row = await store.LockAsync(workspaceId, deliveryId, ct)
                  ?? throw new WorkspaceProblemException(404, "delivery_not_found", "The delivery was not found.");
        if (row.AcknowledgedAt.HasValue || row.SkippedAt.HasValue || !row.LastFailedAt.HasValue)
            throw new WorkspaceProblemException(409, "delivery_not_failed",
                "This operation requires a failed delivery awaiting acknowledgment.");
        var now = clock.GetUtcNow();
        if (skip)
        {
            row.SkippedAt = now;
        }
        else
        {
            if (row.LeaseId.HasValue && row.AvailableAt > now)
                throw new WorkspaceProblemException(409, "delivery_in_progress",
                    "A delivery attempt is already in progress.");
            row.LastFailedAt = null;
            row.AvailableAt = now;
        }

        // A reply returning on the pre-intervention lease cannot acknowledge a skipped notification.
        row.LeaseId = null;
        history.RecordDeliveryOperation(workspaceId, active.Version,
            skip ? "notification_skipped" : "notification_retry_requested",
            row.DocumentId, new DeliveryAudit(row.Destination, row.Id, row.Revision, reason.Trim()));
        return View(row);
    }

    private static DeliveryStatus View(RevisionNotification row)
    {
        var status = row.SkippedAt.HasValue ? "skipped" :
            row.AcknowledgedAt.HasValue ? "acknowledged" :
            row.LastFailedAt.HasValue ? "failed" : "pending";
        return new DeliveryStatus(row.Id, row.DocumentId, row.Revision, row.Destination, status, row.LastFailedAt,
            row.AcknowledgedAt, row.SkippedAt);
    }
}