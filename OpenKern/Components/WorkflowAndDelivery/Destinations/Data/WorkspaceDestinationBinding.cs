namespace OpenKern.Components.WorkflowAndDelivery.Destinations.Data;

internal sealed class WorkspaceDestinationBinding
{
    public Guid WorkspaceId { get; init; }
    public required string Name { get; init; }
    public string? TargetProfile { get; set; }
    public string? ProtectedConnection { get; set; }
    public Guid? Revision { get; set; }
}