using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentHistory.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentNumbers.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Data;
using OpenKern.Components.DocumentsAndRelationships.Documents.DataAccess;
using OpenKern.Components.DocumentsAndRelationships.DocumentValidation.Contracts;
using OpenKern.Components.DocumentsAndRelationships.RelationshipRules.Contracts;
using OpenKern.Components.WorkflowAndDelivery.NotificationDelivery.Contracts;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;
using OpenKern.Components.WorkflowAndDelivery.Workflows.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.CrossCutting.ErrorHandling;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.Business;

internal sealed class DocumentWriter(
    IDocumentAccess access,
    DocumentRepository documents,
    IDocumentHistory history,
    IDocumentNumbers numbers,
    IDocumentValues values,
    IDocumentReceipts receipts,
    IWorkflowRules workflows,
    ITransitionAttempts attempts,
    INotificationOutbox notifications,
    IRelationshipRules relationships) : ICheckedTransitionCommit, ITransactionalDocumentEdits
{
    private static readonly JsonElement EmptyFields =
        JsonSerializer.SerializeToElement(new Dictionary<string, string>());

    public async Task<string?> TryCommitAsync(PendingTransition command, CancellationToken ct)
    {
        var actor = new ActorIdentity(command.Issuer, command.Subject);
        var authority = await access.ForActorAsync(command.WorkspaceId, actor, ct);
        var doc = await documents.GetAsync(command.WorkspaceId, command.DocumentId, true, ct);
        authority = authority.ForRecord(doc.State, doc.Fields);
        if (!authority.CanTransition(command.TypeId, command.TransactionId)) return "permission_revoked";
        if (command.Edits.EnumerateObject().Any() && !authority.CanAct(command.TypeId, "edit"))
            return "permission_revoked";
        if (doc.Archived || doc.Revision != command.BaseRevision || doc.State != command.SourceState)
            return "document_changed";
        var type = authority.Definition.DocumentTypes[command.TypeId];
        if (type.Workflow is null ||
            !type.Workflow.Transitions.TryGetValue(command.TransactionId, out var transition) ||
            transition.From != doc.State || transition.To != command.TargetState) return "transition_changed";

        JsonElement merged;
        try
        {
            values.AuthorizePatch(authority, doc.TypeId, command.Edits);
            merged = values.Merge(authority, doc.TypeId, type, doc.Fields, command.Edits, transition.RequiredFields,
                null);
            values.ValidateConditionalRequirements(authority, doc.TypeId, transition, merged);
            await relationships.ValidateNewLinksAsync(command.WorkspaceId, type, doc.Fields, command.Edits, merged, ct);
            await documents.CheckUniqueValuesAsync(doc, type.Unique, merged, ct);
        }
        catch (WorkspaceProblemException ex) when (ex.Status is 403 or 409 or 422)
        {
            return ex.Status == 403 ? "permission_revoked" : "validation_failed";
        }

        await CommitAsync(doc, type, merged, transition.To, actor, "transition", command.TransactionId,
            transition.Notifications, ct);
        return null;
    }

    public Task<DocumentWriteResult> EditAsync(Guid workspaceId, Guid documentId, JsonElement fields,
        long? expectedRevision, Guid? requestId, CancellationToken ct)
    {
        return ChangeAsync(workspaceId, documentId, null, fields, expectedRevision, requestId, ct, false);
    }

    public Task<DocumentWriteResult> EditMembershipAsync(Guid workspaceId, Guid documentId, JsonElement fields,
        long? expectedRevision, CancellationToken ct)
    {
        return ChangeAsync(workspaceId, documentId, null, fields, expectedRevision, null, ct, true);
    }

    public async Task<DocumentWriteResult> CreateAsync(Guid workspaceId, string typeId, JsonElement fields, Guid? key,
        CancellationToken ct)
    {
        var authority = await access.ForCallerAsync(workspaceId, ct);
        Require(authority.HasWorkspaceAccess);
        if (key is { } request &&
            await receipts.ReplayAsync(workspaceId, authority.Actor, request, "create", typeId, null, fields, ct) is
                { } replay)
            return replay;

        Require(authority.CanAct(typeId, "create"));
        var type = authority.Definition.DocumentTypes[typeId];
        authority = authority.ForRecord(type.Workflow?.InitialState, fields);
        values.AuthorizePatch(authority, typeId, fields, creating: true);
        var merged = values.Merge(authority, typeId, type, EmptyFields, fields, [], null);
        await relationships.ValidateNewLinksAsync(workspaceId, type, EmptyFields, fields, merged, ct);
        var doc = new BusinessDocument
        {
            WorkspaceId = workspaceId, DocumentId = Guid.NewGuid(), TypeId = typeId,
            Number = type.NumberPrefix is { } prefix ? await numbers.IssueAsync(workspaceId, typeId, prefix, ct) : null,
            Fields = EmptyFields
        };
        documents.Create(doc);
        await CommitAsync(doc, type, merged, type.Workflow?.InitialState, authority.Actor, "create", null,
            type.CreationNotifications, ct);
        var result = new DocumentWriteResult(201, doc.DocumentId, doc.Revision);
        if (key.HasValue) receipts.Record(result);
        return result;
    }

    public Task<DocumentWriteResult> ChangeAsync(Guid workspaceId, Guid documentId, string? transactionId,
        JsonElement fields, long? expectedRevision, Guid? key, CancellationToken ct)
    {
        return ChangeAsync(workspaceId, documentId, transactionId, fields, expectedRevision, key, ct, false);
    }

    private async Task<DocumentWriteResult> ChangeAsync(Guid workspaceId, Guid documentId, string? transactionId,
        JsonElement fields, long? expectedRevision, Guid? key, CancellationToken ct, bool fromReverseList)
    {
        var authority = await access.ForCallerAsync(workspaceId, ct);
        Require(authority.HasWorkspaceAccess);
        var operation = transactionId is null ? "edit" : "transition";
        var target = transactionId is null ? documentId.ToString("D") : $"{documentId:D}/{transactionId}";
        if (key is { } request && await receipts.ReplayAsync(workspaceId, authority.Actor, request, operation, target,
                expectedRevision, fields, ct) is { } replay)
            return replay;

        var doc = await documents.GetAsync(workspaceId, documentId, true, ct);
        authority = authority.ForRecord(doc.State, doc.Fields);
        var type = authority.Definition.DocumentTypes[doc.TypeId];
        TransitionDefinition? transition = null;
        if (transactionId is not null) Require(authority.CanTransition(doc.TypeId, transactionId));
        var hasEdits = fields.ValueKind == JsonValueKind.Object && fields.EnumerateObject().Any();
        if (transactionId is null || hasEdits) Require(authority.CanAct(doc.TypeId, "edit"));
        // Reverse edits keep unrelated memberships loaded by the kernel. Merge checks read access on every addition.
        if (fromReverseList) values.AuthorizeOwningFields(authority, doc.TypeId, fields);
        else values.AuthorizePatch(authority, doc.TypeId, fields);
        if (transactionId is null && !hasEdits)
            throw new WorkspaceProblemException(422, "invalid_fields", "An edit requires at least one field.");
        if (expectedRevision.HasValue && expectedRevision != doc.Revision)
            throw new WorkspaceProblemException(409, "stale_revision", "The document revision has changed.");
        if (doc.Archived)
            throw new WorkspaceProblemException(409, "document_archived", "Restore the document before changing it.");
        await attempts.EnsureUnlockedAsync(workspaceId, documentId, ct);

        if (transactionId is not null) transition = workflows.Resolve(type, doc.State, transactionId);
        JsonElement merged;
        try
        {
            merged = values.Merge(authority, doc.TypeId, type, doc.Fields, fields, transition?.RequiredFields ?? [],
                null);
            if (transition is not null)
                values.ValidateConditionalRequirements(authority, doc.TypeId, transition, merged);
        }
        catch (WorkspaceProblemException ex) when (ex.Code is "required_field" or "field_comparison" &&
                                                   !authority.CanReadDocument(doc.TypeId, doc.DocumentId))
        {
            throw new WorkspaceProblemException(422, "validation_failed", "Document validation failed.");
        }

        await relationships.ValidateNewLinksAsync(workspaceId, type, doc.Fields, fields, merged, ct);
        DocumentWriteResult result;
        if (transition is { Checks.Count: > 0 })
        {
            await documents.CheckUniqueValuesAsync(doc, type.Unique, merged, ct);
            await access.TrackCallerAsync(workspaceId, authority, ct);
            var pending = new PendingTransition(workspaceId, documentId, doc.TypeId, doc.Revision, transactionId!,
                transition.From, transition.To, fields, DocumentFieldSnapshot.ActiveFields(type, merged),
                authority.Actor.Issuer, authority.Actor.Subject);
            var timeout = transition.TimeoutSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : (TimeSpan?)null;
            var id = attempts.Stage(pending, transition.Checks, timeout);
            doc.WriteFence++;
            result = new DocumentWriteResult(202, documentId, doc.Revision, id);
        }
        else
        {
            await CommitAsync(doc, type, merged, transition?.To ?? doc.State, authority.Actor, operation, transactionId,
                transition?.Notifications ?? [], ct);
            result = new DocumentWriteResult(200, documentId, doc.Revision);
        }

        if (key.HasValue) receipts.Record(result);
        return result;
    }

    private async Task CommitAsync(BusinessDocument doc, DocumentTypeDefinition type, JsonElement fields,
        string? state, ActorIdentity actor, string action, string? transactionId, IReadOnlyList<string> destinations,
        CancellationToken ct)
    {
        var previous = doc.Fields;
        var from = doc.State;
        await documents.SetUniqueValuesAsync(doc, type.Unique, previous, fields, ct);
        doc.Fields = fields;
        doc.State = state;
        doc.Revision++;
        doc.WriteFence++;
        var snapshot = DocumentQueries.View(doc) with { Fields = DocumentFieldSnapshot.ActiveFields(type, fields) };
        history.Append(doc.WorkspaceId, snapshot, DocumentFieldSnapshot.ActiveFields(type, previous), action,
            transactionId, from, actor);
        notifications.Enqueue(doc.WorkspaceId, doc.DocumentId, doc.Revision, destinations);
    }

    internal static void Require(bool allowed)
    {
        if (!allowed)
            throw new WorkspaceProblemException(403, "forbidden", "The document operation requires permission.");
    }
}