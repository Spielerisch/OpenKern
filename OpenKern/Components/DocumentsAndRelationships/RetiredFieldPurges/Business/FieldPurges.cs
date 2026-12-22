using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentArchives.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentHistory.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.RetiredFieldPurges.Contracts;
using OpenKern.Components.DocumentsAndRelationships.RetiredFieldPurges.Data;
using OpenKern.Components.DocumentsAndRelationships.RetiredFieldPurges.DataAccess;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.DocumentsAndRelationships.RetiredFieldPurges.Business;

internal sealed class FieldPurges(SerializableWrite writes) : IFieldPurges
{
    public Task<(FieldPurgeReceipt Receipt, bool Created)> RequestAsync(Guid workspaceId, RequestFieldPurge request,
        CancellationToken ct)
    {
        return writes.RunAsync<FieldPurgeCommands, (FieldPurgeReceipt, bool)>((commands, token) =>
            commands.RequestAsync(workspaceId, request, token), ct);
    }

    public Task<FieldPurgeReceipt> ExecuteAsync(Guid workspaceId, Guid purgeId, CancellationToken ct)
    {
        return writes.RunAsync<FieldPurgeCommands, FieldPurgeReceipt>((commands, token) =>
            commands.ExecuteAsync(workspaceId, purgeId, token), ct);
    }
}

internal sealed class FieldPurgeCommands(
    IDefinitionVersions definitions,
    IRetiredFields retired,
    IWorkspaceAccess access,
    IFieldPurgeRequests requests,
    IDocumentFieldErasure documents,
    IDocumentArchives archives,
    IDocumentHistory history,
    ITransitionAttempts attempts,
    IWorkspaceHistoryWriter audit,
    TimeProvider clock)
{
    public async Task<(FieldPurgeReceipt, bool)> RequestAsync(Guid workspaceId, RequestFieldPurge request,
        CancellationToken ct)
    {
        var active = await RequireActionAsync(workspaceId, "requestFieldPurge", ct);
        await RequireRetiredAsync(workspaceId, active, request.TypeId, request.FieldId, ct);
        var (stored, created) = await requests.CreateOrGetAsync(workspaceId, request.TypeId, request.FieldId,
            new ActorIdentity(access.Issuer, access.Subject), clock.GetUtcNow(), ct);
        if (created)
            audit.RecordFieldAction(workspaceId, active.Version, stored.TypeId, stored.FieldId, "field_purge_requested",
                purgeRequestId: stored.Id);
        return (Receipt(stored), created);
    }

    public async Task<FieldPurgeReceipt> ExecuteAsync(Guid workspaceId, Guid purgeId, CancellationToken ct)
    {
        var active = await RequireActionAsync(workspaceId, "executeFieldPurge", ct);
        var request = await requests.GetForExecutionAsync(workspaceId, purgeId, ct)
                      ?? throw new WorkspaceProblemException(404, "purge_not_found",
                          "The field purge request was not found.");
        if (request.ExecutedAt.HasValue) return Receipt(request);
        var typeId = request.TypeId;
        var fieldId = request.FieldId;
        await RequireRetiredAsync(workspaceId, active, typeId, fieldId, ct);
        await documents.PurgeFieldAsync(workspaceId, typeId, fieldId, ct);
        await archives.PurgeFieldAsync(workspaceId, typeId, fieldId, ct);
        await history.PurgeFieldAsync(workspaceId, typeId, fieldId, ct);
        await attempts.PurgeFieldAsync(workspaceId, typeId, fieldId, ct);

        var now = clock.GetUtcNow();
        await retired.MarkPurgedAsync(workspaceId, typeId, fieldId, now, ct);
        var executed = await requests.CompleteAsync(workspaceId, purgeId,
            new ActorIdentity(access.Issuer, access.Subject), now, ct);
        audit.RecordFieldAction(workspaceId, active.Version, typeId, fieldId, "field_purged", purgeRequestId: purgeId);
        return Receipt(executed);
    }

    private async Task<ActiveDefinition> RequireActionAsync(Guid workspaceId, string action, CancellationToken ct)
    {
        return await definitions.GetAuthorizedAsync(workspaceId, action, ct)
               ?? throw new WorkspaceProblemException(409, "definition_inactive",
                   "The workspace has no active definition.");
    }

    private async Task RequireRetiredAsync(Guid workspaceId, ActiveDefinition active, string typeId, string fieldId,
        CancellationToken ct)
    {
        var live = active.Definition.GetProperty("documentTypes").TryGetProperty(typeId, out var type)
                   && type.GetProperty("fields").TryGetProperty(fieldId, out _);
        if (live || await retired.FindAsync(workspaceId, typeId, fieldId, ct) is null)
            throw new WorkspaceProblemException(409, "field_not_retired",
                "The field must be retired before it can be purged.");
    }

    private static FieldPurgeReceipt Receipt(FieldPurgeRequest request)
    {
        return new FieldPurgeReceipt(
            request.Id, request.WorkspaceId, request.TypeId, request.FieldId,
            request.ExecutedAt.HasValue ? "executed" : "pending",
            new ActorIdentity(request.RequestedByIssuer, request.RequestedBySubject), request.RequestedAt,
            request.ExecutedAt.HasValue
                ? new ActorIdentity(request.ExecutedByIssuer!, request.ExecutedBySubject!)
                : null, request.ExecutedAt);
    }
}