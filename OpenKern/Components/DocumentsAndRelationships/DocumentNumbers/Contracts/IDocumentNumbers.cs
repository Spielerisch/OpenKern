namespace OpenKern.Components.DocumentsAndRelationships.DocumentNumbers.Contracts;

internal interface IDocumentNumbers
{
    Task<string> IssueAsync(Guid workspaceId, string type, string prefix, CancellationToken ct);
}