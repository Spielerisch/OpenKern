using System.Text.Json;

namespace OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;

public sealed record AttemptDetails(
    Guid Id,
    Guid DocumentId,
    string TransactionId,
    string SourceState,
    string TargetState,
    string Status,
    string? Reason,
    string SubmittedBy,
    string SubmittedByIssuer,
    DateTimeOffset CreatedAt,
    DateTimeOffset? FinishedAt,
    string? CancelledByIssuer,
    string? CancelledBySubject);

public sealed record AttemptCancellationResult(Guid Id, string Status);

public sealed record PendingMove(
    Guid AttemptId,
    string TransitionId,
    string Label,
    string SourceState,
    string TargetState,
    string SourceLabel,
    string TargetLabel,
    IReadOnlyDictionary<string, JsonElement> ProposedChanges,
    IReadOnlyDictionary<string, Guid[]>? RestrictedReferences,
    IReadOnlyDictionary<string, Guid[]>? DeletedReferenceIds)
{
    public bool CanCancel { get; init; }
}