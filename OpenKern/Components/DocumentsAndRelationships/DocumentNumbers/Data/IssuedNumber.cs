namespace OpenKern.Components.DocumentsAndRelationships.DocumentNumbers.Data;

internal sealed class IssuedNumber
{
    public Guid WorkspaceId { get; init; }
    public required string TypeId { get; init; }
    public required string Prefix { get; init; }
    public long Sequence { get; init; }
    public required string Number { get; init; }
}