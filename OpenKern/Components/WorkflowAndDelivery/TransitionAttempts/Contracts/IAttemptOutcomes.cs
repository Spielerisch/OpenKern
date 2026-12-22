namespace OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;

internal interface IAttemptOutcomes
{
    Task DecideAsync(Guid attemptId, bool accepted, string? reason, CancellationToken ct);
    Task<DateTimeOffset?> NextDeadlineAsync(CancellationToken ct);
    Task ExpireAsync(CancellationToken ct);
}