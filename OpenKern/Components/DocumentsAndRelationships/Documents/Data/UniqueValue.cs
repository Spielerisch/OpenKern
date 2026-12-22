namespace OpenKern.Components.DocumentsAndRelationships.Documents.Data;

internal sealed class UniqueValue
{
    public Guid WorkspaceId { get; init; }
    public required string TypeId { get; init; }
    public int Rule { get; init; }
    public required byte[] Value { get; init; }
    public Guid DocumentId { get; init; }
}