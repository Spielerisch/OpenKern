using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;

namespace OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;

internal sealed record PendingTransition(
    Guid WorkspaceId,
    Guid DocumentId,
    string TypeId,
    long BaseRevision,
    string TransactionId,
    string SourceState,
    string TargetState,
    JsonElement Edits,
    JsonElement ProposedFields,
    string Issuer,
    string Subject);

internal interface ITransitionAttempts
{
    Task EnsureUnlockedAsync(Guid workspaceId, Guid documentId, CancellationToken ct);
    Task<HashSet<Guid>> PendingDocumentsAsync(Guid workspaceId, Guid[] documentIds, CancellationToken ct);
    Guid Stage(PendingTransition command, IReadOnlyList<string> checks, TimeSpan? timeout = null);

    Task CancelObsoleteAsync(Guid workspaceId, WorkspaceDefinition live, WorkspaceDefinition candidate,
        IReadOnlyList<StateMapping> mappings, ActorIdentity actor, CancellationToken ct);

    Task PurgeFieldAsync(Guid workspaceId, string typeId, string fieldId, CancellationToken ct);
    Task RedactDocumentFieldAsync(Guid workspaceId, Guid documentId, string fieldId, CancellationToken ct);
    Task DeleteDocumentAsync(Guid workspaceId, Guid documentId, CancellationToken ct);
}

// A null rejection reason means Documents staged the new revision, history, and notifications in this transaction.
internal interface ICheckedTransitionCommit
{
    Task<string?> TryCommitAsync(PendingTransition command, CancellationToken ct);
}