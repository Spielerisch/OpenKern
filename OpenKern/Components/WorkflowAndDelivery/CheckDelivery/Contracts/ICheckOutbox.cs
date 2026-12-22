namespace OpenKern.Components.WorkflowAndDelivery.CheckDelivery.Contracts;

internal interface ICheckOutbox
{
    void Enqueue(Guid attemptId, IReadOnlyList<string> destinations);
    Task DiscardAsync(IReadOnlyCollection<Guid> attemptIds, CancellationToken ct);
    Task RebindAsync(Guid workspaceId, string name, CancellationToken ct);
}