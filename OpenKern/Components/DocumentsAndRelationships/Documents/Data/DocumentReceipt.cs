namespace OpenKern.Components.DocumentsAndRelationships.Documents.Data;

internal sealed class DocumentReceipt
{
    public Guid WorkspaceId { get; init; }
    public required string Issuer { get; init; }
    public required string Subject { get; init; }
    public Guid Key { get; init; }
    public required byte[] Digest { get; init; }
    public byte[]? ArchivedStateDigest { get; set; }
    public int Status { get; set; }
    public Guid DocumentId { get; set; }
    public long Revision { get; set; }
    public Guid? AttemptId { get; set; }
}