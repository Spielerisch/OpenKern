using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Relationships.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;

internal interface IRelatedDocumentRows
{
    Task<IReadOnlyList<LinkedDocument>> DescribeAsync(Guid workspace, string type, string field,
        DocumentAuthority actor,
        IReadOnlyList<LinkedDocument> members, CancellationToken ct);
}