namespace OpenKern.Components.DocumentsAndRelationships.Documents.Data;

internal sealed class DeletedDocument
{
    public Guid WorkspaceId { get; init; }
    public Guid DocumentId { get; init; }
    public required string TypeId { get; init; }
    public string? Number { get; init; }
}