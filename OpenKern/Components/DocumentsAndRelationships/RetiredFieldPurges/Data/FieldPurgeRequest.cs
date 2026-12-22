namespace OpenKern.Components.DocumentsAndRelationships.RetiredFieldPurges.Data;

internal sealed class FieldPurgeRequest
{
    public Guid WorkspaceId { get; init; }
    public Guid Id { get; init; }
    public required string TypeId { get; init; }
    public required string FieldId { get; init; }
    public required string RequestedByIssuer { get; init; }
    public required string RequestedBySubject { get; init; }
    public DateTimeOffset RequestedAt { get; init; }
    public string? ExecutedByIssuer { get; set; }
    public string? ExecutedBySubject { get; set; }
    public DateTimeOffset? ExecutedAt { get; set; }
}