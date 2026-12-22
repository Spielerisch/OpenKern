using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.DocumentValidation.Contracts;

internal interface IMigrationDocuments
{
    Task<MigrationDocumentReview> EvaluateAsync(Guid workspaceId, WorkspaceDefinition candidate,
        IReadOnlyList<StateMapping> mappings, IReadOnlyList<FieldBackfill> backfills, CancellationToken ct);

    // The caller has just evaluated these mappings in the same serializable transaction.
    Task ApplyAsync(Guid workspaceId, WorkspaceDefinition candidate, IReadOnlyList<StateMapping> mappings,
        IReadOnlyList<FieldBackfill> backfills,
        ActorIdentity actor, CancellationToken ct);
}

internal sealed record MigrationDocumentReview(bool Ready, IReadOnlyList<MigrationDocumentDiagnostic> Diagnostics, bool CanWriteBackfills)
{
    public IReadOnlyList<BackfillPeople> BackfillPeople { get; init; } = [];
}