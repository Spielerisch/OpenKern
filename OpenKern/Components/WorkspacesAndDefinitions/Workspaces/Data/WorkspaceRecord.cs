namespace OpenKern.Components.WorkspacesAndDefinitions.Workspaces.Data;

internal sealed class WorkspaceRecord
{
    public Guid Id { get; init; }
    public required string CreatorIssuer { get; init; }
    public required string CreatorSubject { get; init; }
    public byte[] DeliveryKey { get; private set; } = null!;
}