using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.WorkflowAndDelivery.CheckDelivery.Contracts;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Data;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.DataAccess;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;
using OpenKern.CrossCutting.ErrorHandling;

namespace OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Business;

internal sealed class TransitionAttempts(
    IAttemptStore store,
    ICheckOutbox checkOutbox,
    TimeProvider clock,
    IWorkspaceAccess access) : ITransitionAttempts
{
    public async Task CancelObsoleteAsync(Guid workspaceId, WorkspaceDefinition live, WorkspaceDefinition candidate,
        IReadOnlyList<StateMapping> mappings, ActorIdentity actor, CancellationToken ct)
    {
        var pending = await store.LoadPendingAsync(workspaceId, ct);
        var cancelled = new List<Guid>();
        foreach (var attempt in pending)
        {
            var oldRule = live.DocumentTypes.GetValueOrDefault(attempt.TypeId)?.Workflow?.Transitions
                .GetValueOrDefault(attempt.TransactionId);
            var newType = candidate.DocumentTypes.GetValueOrDefault(attempt.TypeId);
            var newRule = newType?.Workflow?.Transitions.GetValueOrDefault(attempt.TransactionId);
            if (!mappings.Any(m => m.TypeId == attempt.TypeId && m.From == attempt.SourceState && m.To != m.From) &&
                oldRule is not null && newRule is not null && attempt.SourceState == newRule.From &&
                attempt.TargetState == newRule.To && Nullable.Equals(oldRule.TimeoutSeconds, newRule.TimeoutSeconds) &&
                oldRule.Checks.ToHashSet(StringComparer.Ordinal).SetEquals(newRule.Checks) &&
                attempt.Edits!.Value.EnumerateObject().All(edit => newType!.Fields.ContainsKey(edit.Name)))
                continue;
            attempt.CancelledByIssuer = actor.Issuer;
            attempt.CancelledBySubject = actor.Subject;
            attempt.Finish("cancelled", "definition_changed", clock.GetUtcNow());
            cancelled.Add(attempt.Id);
        }

        if (cancelled.Count > 0) await checkOutbox.DiscardAsync(cancelled, ct);
    }

    public Task PurgeFieldAsync(Guid workspaceId, string typeId, string fieldId, CancellationToken ct)
    {
        return EraseFieldAsync(new AttemptField(workspaceId, fieldId, TypeId: typeId), "field_purged", ct);
    }

    public Task RedactDocumentFieldAsync(Guid workspaceId, Guid documentId, string fieldId, CancellationToken ct)
    {
        return EraseFieldAsync(new AttemptField(workspaceId, fieldId, DocumentId: documentId), "field_redacted", ct);
    }

    public async Task DeleteDocumentAsync(Guid workspaceId, Guid documentId, CancellationToken ct)
    {
        var ids = await store.DocumentAttemptIdsAsync(workspaceId, documentId, ct);
        if (ids.Length > 0)
        {
            await checkOutbox.DiscardAsync(ids, ct);
            await store.DeleteDocumentAsync(workspaceId, documentId, ct);
        }
    }

    public async Task EnsureUnlockedAsync(Guid workspaceId, Guid documentId, CancellationToken ct)
    {
        if (await store.HasPendingAsync(workspaceId, documentId, ct))
            throw new WorkspaceProblemException(409, "transition_pending", "A pending transition locks this document.");
    }

    public Task<HashSet<Guid>> PendingDocumentsAsync(Guid workspaceId, Guid[] documentIds, CancellationToken ct)
    {
        return store.PendingDocumentsAsync(workspaceId, documentIds, ct);
    }

    public Guid Stage(PendingTransition command, IReadOnlyList<string> checks, TimeSpan? timeout = null)
    {
        var now = clock.GetUtcNow();
        var attempt = new TransitionAttempt
        {
            Id = Guid.NewGuid(), WorkspaceId = command.WorkspaceId, DocumentId = command.DocumentId,
            TypeId = command.TypeId, BaseRevision = command.BaseRevision, TransactionId = command.TransactionId,
            SourceState = command.SourceState, TargetState = command.TargetState, Issuer = command.Issuer,
            Subject = command.Subject, Edits = command.Edits.Clone(), ProposedFields = command.ProposedFields.Clone(),
            ProposedFieldIds = command.ProposedFields.EnumerateObject().Select(field => field.Name).ToArray(),
            CreatedAt = now, Deadline = timeout is { } duration ? now + duration : null
        };
        store.Add(attempt);
        checkOutbox.Enqueue(attempt.Id, checks);
        return attempt.Id;
    }

    private async Task EraseFieldAsync(AttemptField field, string reason, CancellationToken ct)
    {
        // A leased receiver could otherwise return a decision or echo a value it read before the purge.
        var pending = await store.LoadPendingWithFieldAsync(field, ct);
        foreach (var attempt in pending)
        {
            attempt.CancelledByIssuer = access.Issuer;
            attempt.CancelledBySubject = access.Subject;
            attempt.Finish("cancelled", reason, clock.GetUtcNow());
        }

        if (pending.Count > 0) await checkOutbox.DiscardAsync(pending.Select(a => a.Id).ToArray(), ct);

        await store.RedactDeclineReasonsAsync(field, ct);
    }
}
