using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentArchives.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentHistory.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.DataAccess;
using OpenKern.Components.DocumentsAndRelationships.DocumentValidation.Contracts;
using OpenKern.Components.DocumentsAndRelationships.RelationshipRules.Contracts;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.CrossCutting.ErrorHandling;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.Business;

internal sealed class DocumentArchiveWriter(
    IDocumentAccess access,
    DocumentRepository documents,
    IDocumentArchives archives,
    IDocumentHistory history,
    IDocumentValues values,
    IDocumentReceipts receipts,
    ITransitionAttempts attempts,
    IRelationshipRules relationships)
{
    public async Task<DocumentWriteResult> SetArchivedAsync(Guid workspaceId, Guid documentId, bool archiving,
        string? state,
        JsonElement fields, long? expectedRevision, Guid? key, CancellationToken ct)
    {
        var authority = await access.ForCallerAsync(workspaceId, ct);
        DocumentWriter.Require(authority.HasWorkspaceAccess);
        var action = archiving ? "archive" : "restore";
        if (key is { } request)
        {
            JsonElement payload;
            try
            {
                payload = JsonSerializer.SerializeToElement(new { state, fields });
            }
            catch (InvalidOperationException)
            {
                throw new WorkspaceProblemException(400, "invalid_request", "Invalid JSON field values.");
            }

            var replay = await receipts.ReplayAsync(workspaceId, authority.Actor, request, action,
                documentId.ToString("D"),
                expectedRevision, payload, ct);
            if (replay is not null) return replay;
        }

        var doc = await documents.GetAsync(workspaceId, documentId, true, ct);
        authority = authority.ForState(doc.State);
        DocumentWriter.Require(authority.CanAct(doc.TypeId, action));
        if (expectedRevision.HasValue && doc.Revision != expectedRevision)
            throw new WorkspaceProblemException(409, "stale_revision", "The document revision has changed.");
        if (doc.Archived == archiving)
            throw archiving
                ? new WorkspaceProblemException(409, "document_archived", "The document is already archived.")
                : new WorkspaceProblemException(409, "document_active", "The document is already active.");
        await attempts.EnsureUnlockedAsync(workspaceId, documentId, ct);

        var type = authority.Definition.DocumentTypes[doc.TypeId];
        var from = doc.State;
        var previous = doc.Fields;
        var nextFields = previous;
        var nextState = from;
        if (archiving)
        {
            archives.Capture(workspaceId, documentId, doc.Revision + 1, from,
                DocumentFieldSnapshot.ActiveFields(type, previous), type);
        }
        else
        {
            var snapshot = await archives.GetAsync(workspaceId, documentId, doc.Revision, ct);
            nextState = RestoreState(type.Workflow, snapshot.State, state);
            var archiveReader = authority;
            authority = authority.ForRecord(nextState,
                DocumentFieldSnapshot.RestoreFields(type, snapshot.Fields, previous));
            if (fields.ValueKind == JsonValueKind.Object && fields.EnumerateObject().Any())
                DocumentWriter.Require(authority.CanAct(doc.TypeId, "edit"));
            values.AuthorizePatch(authority, doc.TypeId, fields);
            try
            {
                nextFields = values.Merge(authority, doc.TypeId, type,
                    DocumentFieldSnapshot.RestoreFields(type, snapshot.Fields, previous), fields, [], archiveReader);
                await relationships.ValidateNewLinksAsync(workspaceId, type, snapshot.Fields, fields, nextFields, ct);
            }
            catch (WorkspaceProblemException ex) when (ex.Status == 422 &&
                                                       !authority.CanReadDocument(doc.TypeId, documentId))
            {
                throw new WorkspaceProblemException(422, "invalid_restore",
                    "The restored document must satisfy the active definition.");
            }
        }

        await documents.SetArchiveReservationsAsync(doc, type, archiving, nextFields, ct);
        doc.Archived = archiving;
        doc.State = nextState;
        doc.Fields = nextFields;
        doc.Revision++;
        doc.WriteFence++;
        var revision = DocumentQueries.View(doc) with { Fields = DocumentFieldSnapshot.ActiveFields(type, nextFields) };
        history.Append(workspaceId, revision, DocumentFieldSnapshot.ActiveFields(type, previous), action, null, from,
            authority.Actor);
        var result = new DocumentWriteResult(200, documentId, doc.Revision);
        if (key.HasValue) receipts.Record(result);
        return result;
    }

    private static string? RestoreState(WorkflowDefinition? workflow, string? archivedState, string? requestedState)
    {
        if (workflow is null && requestedState is null) return null;
        var state = requestedState ?? archivedState;
        if (state is not null && workflow?.States.ContainsKey(state) == true) return state;
        throw new WorkspaceProblemException(422, "invalid_restore_state",
            "Select a valid state for the current document type.");
    }
}