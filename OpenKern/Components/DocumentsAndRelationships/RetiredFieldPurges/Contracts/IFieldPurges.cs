namespace OpenKern.Components.DocumentsAndRelationships.RetiredFieldPurges.Contracts;

public interface IFieldPurges
{
    Task<(FieldPurgeReceipt Receipt, bool Created)> RequestAsync(Guid workspaceId, RequestFieldPurge request,
        CancellationToken ct);

    Task<FieldPurgeReceipt> ExecuteAsync(Guid workspaceId, Guid purgeId, CancellationToken ct);
}