namespace OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;

internal interface IDocumentFieldErasure
{
    Task PurgeFieldAsync(Guid workspaceId, string typeId, string fieldId, CancellationToken ct);
}