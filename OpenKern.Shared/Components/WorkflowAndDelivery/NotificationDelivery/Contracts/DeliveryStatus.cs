using System.Text.Json.Serialization;

namespace OpenKern.Components.WorkflowAndDelivery.NotificationDelivery.Contracts;

public sealed record DeliveryStatus(
    Guid Id,
    Guid DocumentId,
    long Revision,
    string Destination,
    string Status,
    DateTimeOffset? LastFailedAt,
    DateTimeOffset? AcknowledgedAt,
    DateTimeOffset? SkippedAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DeliveryIntervention(string Reason);