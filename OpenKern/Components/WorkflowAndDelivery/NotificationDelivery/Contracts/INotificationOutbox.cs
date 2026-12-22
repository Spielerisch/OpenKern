namespace OpenKern.Components.WorkflowAndDelivery.NotificationDelivery.Contracts;

internal interface INotificationOutbox
{
    void Enqueue(Guid workspaceId, Guid documentId, long revision, IReadOnlyList<string> destinations);
    Task DeleteDocumentAsync(Guid workspaceId, Guid documentId, CancellationToken ct);
    Task RebindAsync(Guid workspaceId, string name, CancellationToken ct);
}