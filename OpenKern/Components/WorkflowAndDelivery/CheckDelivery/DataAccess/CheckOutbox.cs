using Microsoft.EntityFrameworkCore;
using OpenKern.Components.WorkflowAndDelivery.CheckDelivery.Contracts;
using OpenKern.Components.WorkflowAndDelivery.CheckDelivery.Data;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.WorkflowAndDelivery.CheckDelivery.DataAccess;

internal sealed class CheckOutbox(OpenKernDbContext db, TimeProvider clock) : ICheckOutbox
{
    public Task DiscardAsync(IReadOnlyCollection<Guid> attemptIds, CancellationToken ct)
    {
        return db.Set<TransitionCheck>().Where(check => attemptIds.Contains(check.AttemptId)).ExecuteDeleteAsync(ct);
    }

    public Task RebindAsync(Guid workspaceId, string name, CancellationToken ct)
    {
        return db.Database.ExecuteSqlInterpolatedAsync($"""
                                                        UPDATE transition_checks AS c SET lease_id = NULL, accepted = FALSE, accepted_receiver = NULL, available_at = {clock.GetUtcNow()}
                                                        FROM transition_attempts AS a WHERE a.id = c.attempt_id AND a.workspace_id = {workspaceId}
                                                          AND a.status = 'pending' AND c.destination = {name}
                                                        """, ct);
    }

    public void Enqueue(Guid attemptId, IReadOnlyList<string> destinations)
    {
        foreach (var name in destinations)
            db.Add(new TransitionCheck
            {
                Id = Guid.NewGuid(), AttemptId = attemptId, Destination = name, AvailableAt = clock.GetUtcNow()
            });
    }
}