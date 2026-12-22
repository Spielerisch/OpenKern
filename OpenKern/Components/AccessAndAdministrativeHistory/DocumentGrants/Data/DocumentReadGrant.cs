namespace OpenKern.Components.AccessAndAdministrativeHistory.DocumentGrants.Data;

internal sealed class DocumentReadGrant
{
    public Guid WorkspaceId { get; init; }
    public Guid DocumentId { get; init; }
    public required string Issuer { get; init; }
    public required string Subject { get; init; }
}