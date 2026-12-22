using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenKern.Components.WorkflowAndDelivery.CheckDelivery.Data;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Data;
using OpenKern.Components.WorkflowAndDelivery.Workflows.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Workspaces.Data;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.WorkflowAndDelivery.CheckDelivery.DataAccess;

internal sealed record LeasedCheck(TransitionCheck Check, string Status, DateTimeOffset? Deadline);
internal sealed record CheckProposal(string Destination, Guid AttemptId, Guid DocumentId, string TypeId,
    string TransactionId, string SourceState, string TargetState, string Status, DateTimeOffset? Deadline,
    JsonElement? ProposedFields);

internal interface ICheckStore
{
    Task<DeliveryClaim> ClaimOrScheduleAsync(DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken ct);
    Task RetryAsync(LeasedDelivery delivery, DateTimeOffset next, CancellationToken ct);
    Task<LeasedCheck?> LoadLeasedAsync(LeasedDelivery delivery, CancellationToken ct);
    Task<List<TransitionCheck>> LoadOtherChecksAsync(TransitionCheck check, CancellationToken ct);
    Task<CheckProposal?> ReadProposalAsync(Guid workspaceId, Guid checkId, CancellationToken ct);
    Task<byte[]> DeliveryKeyAsync(Guid workspaceId, CancellationToken ct);
}

internal sealed class CheckStore(OpenKernDbContext db) : ICheckStore
{
    public async Task<DeliveryClaim> ClaimOrScheduleAsync(DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken ct)
    {
        var row = await (from check in db.Read<TransitionCheck>()
                join attempt in db.Read<TransitionAttempt>() on check.AttemptId equals attempt.Id
                where !check.Accepted && attempt.Status == "pending" &&
                      (attempt.Deadline == null || attempt.Deadline > now)
                orderby check.AvailableAt, check.Id
                select new { check.Id, check.AvailableAt, check.Destination, attempt.WorkspaceId, attempt.DocumentId })
            .FirstOrDefaultAsync(ct);
        if (row is null) return default;
        if (row.AvailableAt > now) return new(null, row.AvailableAt);
        var lease = Guid.NewGuid();
        var changed = await db.Set<TransitionCheck>().Where(c => c.Id == row.Id && c.AvailableAt <= now && !c.Accepted)
            .ExecuteUpdateAsync(update => update.SetProperty(c => c.AvailableAt, leaseUntil)
                .SetProperty(c => c.LeaseId, lease), ct);
        return changed == 1
            ? new(new LeasedDelivery(row.Id, lease, row.WorkspaceId, row.Destination, row.DocumentId, null), null)
            : new(null, now);
    }

    public Task RetryAsync(LeasedDelivery delivery, DateTimeOffset next, CancellationToken ct)
    {
        return db.Set<TransitionCheck>().Where(c => c.Id == delivery.Id && c.LeaseId == delivery.LeaseId)
            .ExecuteUpdateAsync(
                update => update.SetProperty(c => c.AvailableAt, next).SetProperty(c => c.LeaseId, (Guid?)null), ct);
    }

    public Task<LeasedCheck?> LoadLeasedAsync(LeasedDelivery delivery, CancellationToken ct) =>
        (from leased in db.Set<TransitionCheck>()
         join attempt in db.Read<TransitionAttempt>() on leased.AttemptId equals attempt.Id
         where leased.Id == delivery.Id && leased.LeaseId == delivery.LeaseId && !leased.Accepted
         select new LeasedCheck(leased, attempt.Status, attempt.Deadline)).AsTracking().SingleOrDefaultAsync(ct);

    public Task<List<TransitionCheck>> LoadOtherChecksAsync(TransitionCheck check, CancellationToken ct) =>
        db.Set<TransitionCheck>().Where(c => c.AttemptId == check.AttemptId && c.Id != check.Id).ToListAsync(ct);

    public Task<CheckProposal?> ReadProposalAsync(Guid workspaceId, Guid checkId, CancellationToken ct) =>
        (from check in db.Read<TransitionCheck>()
         join attempt in db.Read<TransitionAttempt>() on check.AttemptId equals attempt.Id
         where check.Id == checkId && attempt.WorkspaceId == workspaceId
         select new CheckProposal(check.Destination, attempt.Id, attempt.DocumentId, attempt.TypeId,
             attempt.TransactionId, attempt.SourceState, attempt.TargetState, attempt.Status, attempt.Deadline,
             attempt.ProposedFields)).SingleOrDefaultAsync(ct);

    public Task<byte[]> DeliveryKeyAsync(Guid workspaceId, CancellationToken ct) =>
        db.Read<WorkspaceRecord>().Where(w => w.Id == workspaceId).Select(w => w.DeliveryKey).SingleAsync(ct);
}
