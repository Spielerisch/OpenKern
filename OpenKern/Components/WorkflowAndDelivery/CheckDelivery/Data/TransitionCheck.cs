namespace OpenKern.Components.WorkflowAndDelivery.CheckDelivery.Data;

internal sealed class TransitionCheck
{
    public Guid Id { get; init; }
    public Guid AttemptId { get; init; }
    public required string Destination { get; init; }
    public bool Accepted { get; set; }
    public byte[]? AcceptedReceiver { get; set; }
    public DateTimeOffset AvailableAt { get; set; }
    public Guid? LeaseId { get; set; }
}