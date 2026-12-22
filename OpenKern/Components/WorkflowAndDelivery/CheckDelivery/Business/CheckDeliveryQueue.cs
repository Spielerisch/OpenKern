using System.Security.Cryptography;
using OpenKern.Components.WorkflowAndDelivery.CheckDelivery.Data;
using OpenKern.Components.WorkflowAndDelivery.CheckDelivery.DataAccess;
using OpenKern.Components.WorkflowAndDelivery.Destinations.Contracts;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;
using OpenKern.Components.WorkflowAndDelivery.Workflows.Contracts;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.WorkflowAndDelivery.CheckDelivery.Business;

internal sealed class CheckDeliveryQueue(ICheckStore store, SerializableWrite transaction) : ICheckDeliveryQueue
{
    public Task<DeliveryClaim> ClaimOrScheduleAsync(DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken ct) =>
        store.ClaimOrScheduleAsync(now, leaseUntil, ct);

    public Task FinishAsync(LeasedDelivery delivery, bool accepted, string? reason, CancellationToken ct)
    {
        return transaction.RunAsync<CheckDecision, bool>(
            (command, token) => command.DecideAsync(delivery, accepted, reason, token), ct);
    }

    public Task RetryAsync(LeasedDelivery delivery, DateTimeOffset next, CancellationToken ct) =>
        store.RetryAsync(delivery, next, ct);
}

internal sealed class CheckDecision(
    ICheckStore store,
    IAttemptOutcomes attempts,
    TimeProvider clock,
    IDeliveryDestinations destinations,
    ReceiverApprovalKeys approvalKeys)
{
    public async Task<bool> DecideAsync(LeasedDelivery delivery, bool accepted, string? reason, CancellationToken ct)
    {
        var row = await store.LoadLeasedAsync(delivery, ct);
        if (row is null) return false;

        var check = row.Check;
        check.LeaseId = null;
        if (row.Status != "pending") return false;
        if (row.Deadline <= clock.GetUtcNow())
        {
            await attempts.DecideAsync(check.AttemptId, false, null, ct);
            return false;
        }

        var receiver = await destinations.ResolveAsync(delivery.WorkspaceId, check.Destination, ct);
        if (receiver is null || !receiver.Matches(delivery.SentTo))
        {
            Requeue(check);
            return false;
        }

        if (!accepted)
        {
            await attempts.DecideAsync(check.AttemptId, false, reason, ct);
            return true;
        }

        check.Accepted = true;
        var others = await store.LoadOtherChecksAsync(check, ct);
        if (others.Count > 0)
        {
            var key = await approvalKeys.ForWorkspaceAsync(delivery.WorkspaceId, ct);
            check.AcceptedReceiver = ReceiverApprovalKeys.Sign(key, check, receiver);
            if (others.Any(c => !c.Accepted)) return true;

            // Previously accepted receivers may have changed while a different check was pending, or during a restart.
            foreach (var prior in others)
            {
                var current = await destinations.ResolveAsync(delivery.WorkspaceId, prior.Destination, ct);
                if (current is null || prior.AcceptedReceiver is null ||
                    !CryptographicOperations.FixedTimeEquals(prior.AcceptedReceiver,
                        ReceiverApprovalKeys.Sign(key, prior, current)))
                    Requeue(prior);
            }

            if (others.Any(c => !c.Accepted)) return true;
        }

        await attempts.DecideAsync(check.AttemptId, true, null, ct);
        return true;
    }

    private void Requeue(TransitionCheck check)
    {
        check.Accepted = false;
        check.AcceptedReceiver = null;
        check.LeaseId = null;
        check.AvailableAt = clock.GetUtcNow();
    }
}