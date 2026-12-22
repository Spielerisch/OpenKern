namespace OpenKern.Components.AccessAndAdministrativeHistory.DocumentGrants.Contracts;

internal interface IDocumentGrantErasure
{
    Task RemoveAllAsync(Guid workspaceId, Guid documentId, CancellationToken ct);
}