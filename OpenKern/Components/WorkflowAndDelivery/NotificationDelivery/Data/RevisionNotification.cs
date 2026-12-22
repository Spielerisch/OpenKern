namespace OpenKern.Components.WorkflowAndDelivery.NotificationDelivery.Data;

internal sealed class RevisionNotification
{
    public Guid Id { get; init; }
    public Guid WorkspaceId { get; init; }
    public Guid DocumentId { get; init; }
    public long Revision { get; init; }
    public required string Destination { get; init; }
    public DateTimeOffset AvailableAt { get; set; }
    public Guid? LeaseId { get; set; }
    public DateTimeOffset? AcknowledgedAt { get; set; }
    public DateTimeOffset? LastFailedAt { get; set; }
    public DateTimeOffset? SkippedAt { get; set; }
}