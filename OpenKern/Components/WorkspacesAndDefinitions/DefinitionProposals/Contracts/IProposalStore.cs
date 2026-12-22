using System.Text.Json;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;

internal interface IProposalStore
{
    Task<PendingProposal[]> PendingListAsync(Guid workspaceId, CancellationToken ct);
    Guid StageInitial(Guid workspaceId, JsonElement definition);
    Guid Stage(Guid workspaceId, int baseVersion, JsonElement definition);

    Task ReplaceAsync(Guid workspaceId, Guid proposalId, int? baseVersion, JsonElement definition,
        CancellationToken ct);

    Task SaveBackfillsAsync(Guid workspaceId, Guid proposalId, FieldBackfill[] backfills, CancellationToken ct);

    Task SaveMappingsAsync(Guid workspaceId, Guid proposalId, IReadOnlyList<StateMapping> mappings,
        CancellationToken ct);

    Task<ProposalCandidate> GetAsync(Guid workspaceId, Guid proposalId, CancellationToken ct);
    Task<ClaimMapping[]> PendingAdminMappingsAsync(Guid workspaceId, string[] liveAdminRoles, CancellationToken ct);
    Task MarkAppliedAsync(Guid workspaceId, Guid proposalId, int version, CancellationToken ct);
}

internal sealed record ProposalCandidate(
    Guid Id,
    int? BaseVersion,
    int? AppliedVersion,
    JsonElement Definition,
    JsonElement? StoredMappings)
{
    public JsonElement? StoredBackfills { get; init; }
    public FieldBackfill[] Backfills => StoredBackfills?.Deserialize<FieldBackfill[]>(JsonSerializerOptions.Web) ?? [];

    // Existing arrays are confirmed mappings. A correction retains the old choices
    // for the editor but removes them from the mappings used for migration.
    public StateMapping[] Mappings => StoredMappings is { ValueKind: JsonValueKind.Array } confirmed
        ? confirmed.Deserialize<StateMapping[]>(JsonSerializerOptions.Web)!
        : [];

    public StateMapping[] PreviousMappings => StoredMappings is { ValueKind: JsonValueKind.Object } pending
        ? pending.GetProperty("previous").Deserialize<StateMapping[]>(JsonSerializerOptions.Web)!
        : [];
}