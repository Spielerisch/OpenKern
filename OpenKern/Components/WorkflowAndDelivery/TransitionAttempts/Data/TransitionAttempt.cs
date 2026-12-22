using System.Text.Json;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;

namespace OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Data;

internal sealed class TransitionAttempt
{
    internal const string GenericDeclineReason = "The receiver declined this transition.";
    public Guid Id { get; init; }
    public Guid WorkspaceId { get; init; }
    public Guid DocumentId { get; init; }
    public required string TypeId { get; init; }
    public long BaseRevision { get; init; }
    public required string TransactionId { get; init; }
    public required string SourceState { get; init; }
    public required string TargetState { get; init; }
    public required string Issuer { get; init; }
    public required string Subject { get; init; }
    public JsonElement? Edits { get; set; }

    public JsonElement? ProposedFields { get; set; }

    // IDs survive completion so that an unstructured receiver reply can be withheld or erased with its inputs.
    public string[]? ProposedFieldIds { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? Deadline { get; init; }
    public string Status { get; set; } = "pending";
    public string? Reason { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public string? CancelledByIssuer { get; set; }
    public string? CancelledBySubject { get; set; }

    public PendingTransition PendingCommand()
    {
        return new PendingTransition(WorkspaceId, DocumentId, TypeId, BaseRevision, TransactionId,
            SourceState, TargetState, Edits!.Value, ProposedFields!.Value, Issuer, Subject);
    }

    public void Finish(string status, string? reason, DateTimeOffset now)
    {
        Status = status;
        Reason = reason;
        FinishedAt = now;
        Edits = null;
        ProposedFields = null;
    }
}