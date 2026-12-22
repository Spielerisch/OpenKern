using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.Relationships.Contracts;

public interface IIncomingRelationships
{
    Task<IncomingRelationship[]> DiscoverAsync(Guid workspaceId, Guid targetId, string? language, CancellationToken ct);

    Task<IncomingDocumentPage> ListAsync(Guid workspaceId, Guid targetId, string ownerType, string field,
        int offset, int limit, CancellationToken ct, bool candidates = false, string? text = null);

    Task<DocumentWriteResult> MoveAsync(Guid workspaceId, Guid targetId, MoveReferenceRequest request,
        Guid? requestId, CancellationToken ct);

    Task<DocumentWriteResult> SetMembershipAsync(Guid workspaceId, Guid targetId, LinkMembershipRequest request,
        bool add, Guid? requestId, CancellationToken ct);
}