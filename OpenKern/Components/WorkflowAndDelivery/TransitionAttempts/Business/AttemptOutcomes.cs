using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Data;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.DataAccess;

namespace OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Business;

internal sealed class AttemptOutcomes(IAttemptStore store, ICheckedTransitionCommit documents, TimeProvider clock)
    : IAttemptOutcomes
{
    public async Task DecideAsync(Guid attemptId, bool accepted, string? reason, CancellationToken ct)
    {
        var attempt = await store.LoadForDecisionAsync(attemptId, ct);
        if (attempt.Status != "pending") return;

        var now = clock.GetUtcNow();
        if (attempt.Deadline <= now)
        {
            attempt.Finish("expired", "deadline_expired", now);
        }
        else if (!accepted)
        {
            attempt.Finish("declined",
                string.IsNullOrWhiteSpace(reason) ? TransitionAttempt.GenericDeclineReason : reason, now);
        }
        else
        {
            var rejection = await documents.TryCommitAsync(attempt.PendingCommand(), ct);
            attempt.Finish(rejection is null ? "accepted" : "cancelled", rejection, now);
        }
    }

    public Task<DateTimeOffset?> NextDeadlineAsync(CancellationToken ct)
    {
        return store.NextDeadlineAsync(ct);
    }

    public async Task ExpireAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var due = await store.LoadDueAsync(now, ct);
        foreach (var attempt in due)
            attempt.Finish("expired", "deadline_expired", now);
    }
}