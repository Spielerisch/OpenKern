using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Relationships.Contracts;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Data;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.DataAccess;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Business;

internal sealed class AttemptQueries(
    IAttemptReader attemptsReader,
    RepeatableRead reads,
    IDocumentAccess access,
    SerializableWrite transaction,
    IDeletedReferenceReads deletedReferences)
    : IAttemptQueries
{
    public async Task<PendingMove?> CurrentAsync(Guid workspaceId, Guid documentId, string? language,
        CancellationToken ct)
    {
        RequestedLanguage.RequireValid(language);
        await using var snapshot = await reads.BeginAsync(ct);
        var reader = await access.ForCallerAsync(workspaceId, ct);
        if (!reader.HasWorkspaceAccess)
            throw new WorkspaceProblemException(403, "forbidden", "Document read access is required.");
        var doc = await attemptsReader.DocumentAsync(workspaceId, documentId, ct)
                  ?? throw new WorkspaceProblemException(404, "document_not_found", "The document was not found.");
        if (!reader.CanReadDocument(doc.TypeId, documentId))
            throw new WorkspaceProblemException(403, "forbidden", "Document read access is required.");
        var attempt = await attemptsReader.PendingAsync(workspaceId, documentId, ct);
        if (attempt is null) return null;

        reader = reader.ForRecord(doc.State, doc.Fields);
        var changes = new Dictionary<string, JsonElement>();
        foreach (var edit in attempt.Edits!.Value.EnumerateObject())
        {
            if (!reader.CanSeeField(doc.TypeId, edit.Name)) continue;
            if (attempt.ProposedFields!.Value.TryGetProperty(edit.Name, out var value))
            {
                if (reader.TryProjectValue(doc.TypeId, edit.Name, value, out var visible)) changes[edit.Name] = visible;
            }
            else if (!doc.Fields.TryGetProperty(edit.Name, out var previous) ||
                     reader.CanReadValue(doc.TypeId, edit.Name, previous))
            {
                changes[edit.Name] = JsonSerializer.SerializeToElement<object?>(null);
            }
        }

        var shown = JsonSerializer.SerializeToElement(changes);
        var labels = new DefinitionLabels(reader.Definition, language).TypeLabels(doc.TypeId);
        return new PendingMove(attempt.Id, attempt.TransactionId, labels.Transitions[attempt.TransactionId],
            attempt.SourceState,
            attempt.TargetState, labels.States[attempt.SourceState], labels.States[attempt.TargetState], changes,
            reader.RestrictedReferences(doc.TypeId, shown),
            await deletedReferences.DeletedIdsForFieldsAsync(workspaceId, doc.TypeId, reader, shown, ct))
            { CanCancel = reader.CanAct(doc.TypeId, "cancelTransition") };
    }

    public async Task<IReadOnlyList<AttemptDetails>> ListAsync(Guid workspaceId, Guid documentId, CancellationToken ct)
    {
        await using var snapshot = await reads.BeginAsync(ct);
        var document = await attemptsReader.DocumentStateAsync(workspaceId, documentId, ct)
                       ?? throw new WorkspaceProblemException(404, "document_not_found", "The document was not found.");
        var authority = await access.ForCallerAsync(workspaceId, ct);
        authority = authority.ForState(document.State);
        if (!authority.CanAct(document.TypeId, "readHistory") ||
            !authority.CanReadDocument(document.TypeId, documentId))
            throw new WorkspaceProblemException(403, "forbidden",
                "Reading the attempt history requires document and history access.");
        var attempts = await attemptsReader.HistoryAsync(workspaceId, documentId, ct);
        return attempts.Select(a => Details(a, authority)).ToArray();
    }

    public async Task<AttemptDetails> GetAsync(Guid workspaceId, Guid documentId, Guid attemptId, CancellationToken ct)
    {
        await using var snapshot = await reads.BeginAsync(ct);
        var attempt = await attemptsReader.FindAsync(workspaceId, documentId, attemptId, ct) ?? Missing();
        var authority = await access.ForCallerAsync(workspaceId, ct);
        authority = authority.ForState(await attemptsReader.CurrentStateAsync(workspaceId, documentId, ct));
        if (!authority.CanReadDocument(attempt.TypeId, documentId) || !(IsSubmitter(attempt, authority.Actor) ||
                                                                        authority.CanAct(attempt.TypeId, "readHistory")
                                                                        || authority.CanAct(attempt.TypeId,
                                                                            "cancelTransition")))
            throw new WorkspaceProblemException(403, "forbidden", "The attempt requires document and attempt access.");
        return Details(attempt, authority);
    }

    public Task<AttemptCancellationResult> CancelAsync(Guid workspaceId, Guid documentId, Guid attemptId,
        CancellationToken ct)
    {
        return transaction.RunAsync<AttemptCancellation, AttemptCancellationResult>((service, token) =>
            service.CancelAsync(workspaceId, documentId, attemptId, token), ct);
    }

    internal static TransitionAttempt Missing()
    {
        throw new WorkspaceProblemException(404, "attempt_not_found", "The document transition attempt was not found.");
    }

    private static bool IsSubmitter(TransitionAttempt a, ActorIdentity actor)
    {
        return a.Issuer == actor.Issuer && a.Subject == actor.Subject;
    }

    private static AttemptDetails Details(TransitionAttempt a, DocumentAuthority authority)
    {
        // A free-text reply can quote proposed values. Show it only while all its inputs remain visible.
        var reason = a.Status == "declined" && (!IsSubmitter(a, authority.Actor) ||
                                                a.ProposedFieldIds is null || !a.ProposedFieldIds.All(field =>
                                                    authority.CanReadField(a.TypeId, field)))
            ? "receiver_declined"
            : a.Reason;
        if (a.Status == "declined" && string.IsNullOrWhiteSpace(reason))
            reason = TransitionAttempt.GenericDeclineReason;
        return new AttemptDetails(a.Id, a.DocumentId, a.TransactionId, a.SourceState, a.TargetState, a.Status, reason,
            a.Subject, a.Issuer, a.CreatedAt, a.FinishedAt, a.CancelledByIssuer, a.CancelledBySubject);
    }
}

internal sealed class AttemptCancellation(
    IAttemptStore store, IAttemptReader attemptsReader, IDocumentAccess access, TimeProvider clock)
{
    public async Task<AttemptCancellationResult> CancelAsync(Guid workspaceId, Guid documentId, Guid attemptId,
        CancellationToken ct)
    {
        var attempt = await store.LoadForCancellationAsync(workspaceId, documentId, attemptId, ct)
                      ?? AttemptQueries.Missing();
        var authority = await access.ForCallerAsync(workspaceId, ct);
        authority = authority.ForState(await attemptsReader.CurrentStateAsync(workspaceId, documentId, ct));
        if (!authority.CanAct(attempt.TypeId, "cancelTransition"))
            throw new WorkspaceProblemException(403, "forbidden", "Cancelling a transition requires permission.");
        if (attempt.Status != "pending")
            throw new WorkspaceProblemException(409, "attempt_finished",
                "The transition attempt has already finished.");
        attempt.CancelledByIssuer = authority.Actor.Issuer;
        attempt.CancelledBySubject = authority.Actor.Subject;
        attempt.Finish("cancelled", "cancelled_by_caller", clock.GetUtcNow());
        return new AttemptCancellationResult(attempt.Id, attempt.Status);
    }
}