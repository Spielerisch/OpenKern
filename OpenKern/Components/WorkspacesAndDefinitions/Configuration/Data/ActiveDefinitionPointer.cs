namespace OpenKern.Components.WorkspacesAndDefinitions.Configuration.Data;

internal sealed class ActiveDefinitionPointer
{
    public Guid WorkspaceId { get; init; }
    public int? Version { get; set; }
}