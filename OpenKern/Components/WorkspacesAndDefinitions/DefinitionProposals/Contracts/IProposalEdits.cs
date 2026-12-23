using System.Text.Json;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;

public interface IProposalEdits
{
    Task<ProposalStaged> StageAsync(Guid workspaceId, JsonElement definition, int? baseVersion, CancellationToken ct);
    Task<ProposalStaged> StageStrictAsync(Guid workspaceId, JsonElement definition, int? baseVersion, CancellationToken ct);
    Task<ProposalStaged> ReplaceAsync(Guid workspaceId, Guid proposalId, JsonElement definition, CancellationToken ct);
    Task SetBackfillAsync(Guid workspaceId, Guid proposalId, FieldBackfill backfill, CancellationToken ct);
    Task SetMappingsAsync(Guid workspaceId, Guid proposalId, JsonElement[] mappings, CancellationToken ct);
}
