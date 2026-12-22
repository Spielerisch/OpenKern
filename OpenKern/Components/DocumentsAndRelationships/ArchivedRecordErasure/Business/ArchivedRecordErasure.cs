using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.DocumentGrants.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.Contracts;
using OpenKern.Components.DocumentsAndRelationships.ArchivedRecordErasure.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentArchives.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentHistory.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.RelationshipRules.Contracts;
using OpenKern.Components.WorkflowAndDelivery.NotificationDelivery.Contracts;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.DocumentsAndRelationships.ArchivedRecordErasure.Business;

internal sealed class ArchivedRecordOperations(SerializableWrite writes) : IArchivedRecordErasure
{
    public Task<DocumentWriteResult> RedactAsync(Guid workspaceId, Guid documentId, string fieldId,
        long? expectedRevision,
        Guid? requestId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(fieldId) || fieldId.Contains('\0'))
            throw new WorkspaceProblemException(400, "invalid_request", "Supply the ID of the field to redact.");
        return writes.RunAsync<ArchivedRecordErasureCommand, DocumentWriteResult>((command, token) =>
            command.ExecuteAsync(workspaceId, documentId, fieldId, expectedRevision, requestId, token), ct);
    }

    public Task<DocumentWriteResult> DeleteAsync(Guid workspaceId, Guid documentId, long? expectedRevision,
        Guid? requestId, CancellationToken ct)
    {
        return writes.RunAsync<ArchivedRecordErasureCommand, DocumentWriteResult>((command, token) =>
            command.ExecuteAsync(workspaceId, documentId, null, expectedRevision, requestId, token), ct);
    }
}

internal sealed class ArchivedRecordErasureCommand(
    IDocumentAccess access,
    IArchivedDocumentStore documents,
    IDocumentReceipts receipts,
    IDocumentArchives archives,
    IDocumentHistory history,
    IRetiredFields retiredFields,
    IRelationshipRules relationships,
    ITransitionAttempts attempts,
    INotificationOutbox notifications,
    IDocumentGrantErasure grants,
    IDocumentDefinitionSource definitions,
    IWorkspaceHistoryWriter audit)
{
    public async Task<DocumentWriteResult> ExecuteAsync(Guid workspaceId, Guid documentId, string? fieldId,
        long? expectedRevision, Guid? key, CancellationToken ct)
    {
        var action = fieldId is null ? "deleteArchived" : "redactArchived";
        var authority = await access.ForCallerAsync(workspaceId, ct);
        if (!authority.Definition.DocumentTypes.Keys.Any(type => authority.CanAct(type, action))) throw Forbidden();
        var target = await documents.LockAsync(workspaceId, documentId, ct);
        if (!target.Deleted) authority = authority.ForState(target.State);
        if (!authority.CanAct(target.TypeId, action)) throw Forbidden();
        if (target.Deleted && authority.Definition.DocumentTypes[target.TypeId].ActionStates
                               .TryGetValue(action, out var states)
                           && !(key is { } priorKey && await receipts.CanReplayInStatesAsync(workspaceId,
                               authority.Actor, priorKey,
                               documentId, action, states, ct)))
            throw Forbidden();
        if (key is { } requestId)
        {
            var replay = await receipts.ReplayAsync(workspaceId, authority.Actor, requestId, action,
                documentId.ToString("D"),
                expectedRevision, JsonSerializer.SerializeToElement(fieldId), ct);
            if (replay is not null) return replay;
        }

        if (target.Deleted)
            throw new WorkspaceProblemException(404, "document_not_found", "The document was not found.");
        if (expectedRevision.HasValue && target.Revision != expectedRevision)
            throw new WorkspaceProblemException(409, "stale_revision", "The document revision has changed.");
        if (!target.Archived)
            throw new WorkspaceProblemException(409, "document_active",
                "This operation requires an archived document.");

        if (fieldId is null)
        {
            await relationships.ValidateDeletionAsync(workspaceId, target.TypeId, documentId, authority.Definition, ct);
            await attempts.DeleteDocumentAsync(workspaceId, documentId, ct);
            await notifications.DeleteDocumentAsync(workspaceId, documentId, ct);
            await grants.RemoveAllAsync(workspaceId, documentId, ct);
            await history.DeleteAsync(workspaceId, documentId, ct);
            await archives.DeleteAsync(workspaceId, documentId, ct);
            await documents.DeleteAsync(workspaceId, documentId, target, ct);
        }
        else
        {
            var type = authority.Definition.DocumentTypes[target.TypeId];
            if (!type.Fields.ContainsKey(fieldId) &&
                await retiredFields.FindAsync(workspaceId, target.TypeId, fieldId, ct) is not { PurgedAt: null })
                throw new WorkspaceProblemException(422, "invalid_redaction_field",
                    "Select a current or retained field.");

            await attempts.RedactDocumentFieldAsync(workspaceId, documentId, fieldId, ct);
            await documents.RedactAsync(workspaceId, documentId, fieldId, type.Unique, ct);
            await history.RedactAsync(workspaceId, documentId, fieldId, ct);
            var snapshot = await archives.RedactAsync(workspaceId, documentId, target.Revision, fieldId, ct);
            var revision = new DocumentView(documentId, target.TypeId, target.Number, snapshot.State,
                target.Revision + 1, snapshot.Fields) { Archived = true };
            history.Append(workspaceId, revision, snapshot.Fields, "redact", null, snapshot.State, authority.Actor);
        }

        var version = await definitions.GetActiveVersionAsync(workspaceId, ct);
        audit.RecordArchivedErasure(workspaceId, version, documentId, target.TypeId, target.Number, fieldId);
        var result = new DocumentWriteResult(200, documentId, target.Revision + 1);
        if (key.HasValue) receipts.RecordArchivedAction(result, action, target.State);
        return result;
    }

    private static WorkspaceProblemException Forbidden()
    {
        return new WorkspaceProblemException(403, "forbidden",
            "This action requires its archived document permission.");
    }
}