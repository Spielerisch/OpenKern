using System.Text.Json.Serialization;

namespace OpenKern.Components.WorkflowAndDelivery.Workflows.Contracts;

internal sealed record TransitionCheckMessage(Guid CheckId);

internal sealed record RevisionNotificationMessage(Guid DocumentId,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] long Revision);

internal sealed record TransitionCheckReply(bool Accepted, string? Reason = null);
