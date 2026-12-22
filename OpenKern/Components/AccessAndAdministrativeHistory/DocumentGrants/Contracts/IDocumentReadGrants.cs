using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;

namespace OpenKern.Components.AccessAndAdministrativeHistory.DocumentGrants.Contracts;

public interface IDocumentReadGrants
{
    Task SetAsync(Guid workspaceId, Guid documentId, ActorIdentity grantee, bool grant, CancellationToken ct);
}