using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;

internal interface IMigrationDocumentStore
{
    IAsyncEnumerable<ArchivedDocumentState> ArchivedStatesAsync(Guid workspaceId, string[] typeIds,
        CancellationToken ct);

    IAsyncEnumerable<DocumentForMigration> ReadAsync(Guid workspaceId, WorkspaceDefinition live,
        WorkspaceDefinition candidate,
        IReadOnlyList<FieldBackfill> backfills,
        CancellationToken ct);

    Task ApplyAsync(Guid workspaceId, WorkspaceDefinition live, WorkspaceDefinition candidate,
        IReadOnlyList<StateMapping> mappings, IReadOnlyList<FieldBackfill> backfills, ActorIdentity actor,
        CancellationToken ct);
}

internal sealed record ArchivedDocumentState(Guid DocumentId, string TypeId, string? State);

internal sealed record DocumentForMigration(
    Guid DocumentId,
    string TypeId,
    string? State,
    bool Archived,
    JsonElement Fields,
    IReadOnlyList<UniqueRuleKey> UniqueKeys)
{
    internal JsonElement OriginalFields { get; init; }
    internal FieldBackfill[] Fills { get; init; } = [];
}

internal sealed record UniqueRuleKey(int Rule, string Digest);
