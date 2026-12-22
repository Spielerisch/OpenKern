using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Data;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.DataAccess;

internal sealed class ProposalStore(OpenKernDbContext db) : IProposalStore
{
    public Task<PendingProposal[]> PendingListAsync(Guid workspaceId, CancellationToken ct)
    {
        return db.Read<DefinitionProposal>().Where(p => p.WorkspaceId == workspaceId && p.AppliedVersion == null)
            .OrderBy(p => p.Id).Select(p => new PendingProposal(p.Id, p.BaseVersion)).ToArrayAsync(ct);
    }

    public Guid StageInitial(Guid workspaceId, JsonElement definition)
    {
        return Add(workspaceId, null, definition);
    }

    public Guid Stage(Guid workspaceId, int baseVersion, JsonElement definition)
    {
        return Add(workspaceId, baseVersion, definition);
    }

    public async Task<ProposalCandidate> GetAsync(Guid workspaceId, Guid proposalId, CancellationToken ct)
    {
        return await db.Read<DefinitionProposal>().Where(p => p.WorkspaceId == workspaceId && p.Id == proposalId)
                   .Select(p => new ProposalCandidate(p.Id, p.BaseVersion, p.AppliedVersion, p.Definition, p.Mappings)
                       { StoredBackfills = p.Backfills })
                   .SingleOrDefaultAsync(ct)
               ?? throw new WorkspaceProblemException(404, "proposal_not_found",
                   "The workspace proposal was not found.");
    }

    public Task<ClaimMapping[]> PendingAdminMappingsAsync(Guid workspaceId, string[] liveAdminRoles,
        CancellationToken ct)
    {
        return db.Database.SqlQuery<ClaimMapping>($"""
                                                   SELECT DISTINCT mapping->>'claim' AS "Claim", mapping->>'value' AS "Value", mapping->>'role' AS "Role"
                                                   FROM definition_proposals AS proposal
                                                   CROSS JOIN LATERAL jsonb_array_elements(proposal.definition->'claimMappings') AS mapping
                                                   WHERE proposal.workspace_id = {workspaceId} AND proposal.applied_version IS NULL AND proposal.base_version IS NOT NULL
                                                     AND (mapping->>'role' = ANY({liveAdminRoles}) OR
                                                          (proposal.definition->'roles'->(mapping->>'role')->'workspaceActions') ?| ARRAY['manageRoles', 'assignRoles'])
                                                   """).ToArrayAsync(ct);
    }

    public async Task ReplaceAsync(Guid workspaceId, Guid proposalId, int? baseVersion, JsonElement definition,
        CancellationToken ct)
    {
        var row = await PendingAsync(workspaceId, proposalId, ct);
        row.BaseVersion = baseVersion;
        row.Definition = definition;
        row.Backfills = null;
        if (row.Mappings is { ValueKind: JsonValueKind.Array } confirmed)
            row.Mappings = confirmed.GetArrayLength() > 0
                ? JsonSerializer.SerializeToElement(new { previous = confirmed })
                : null;
    }

    public async Task SaveBackfillsAsync(Guid workspaceId, Guid proposalId, FieldBackfill[] backfills, CancellationToken ct)
    {
        var row = await PendingAsync(workspaceId, proposalId, ct);
        row.Backfills = backfills.Length == 0 ? null : JsonSerializer.SerializeToElement(backfills, JsonSerializerOptions.Web);
    }

    public async Task SaveMappingsAsync(Guid workspaceId, Guid proposalId, IReadOnlyList<StateMapping> mappings,
        CancellationToken ct)
    {
        var row = await PendingAsync(workspaceId, proposalId, ct);
        row.Mappings = JsonSerializer.SerializeToElement(mappings, JsonSerializerOptions.Web);
    }

    public async Task MarkAppliedAsync(Guid workspaceId, Guid proposalId, int version, CancellationToken ct)
    {
        var changed = await db.Set<DefinitionProposal>()
            .Where(p => p.WorkspaceId == workspaceId && p.Id == proposalId && p.AppliedVersion == null)
            .ExecuteUpdateAsync(update => update.SetProperty(p => p.AppliedVersion, version), ct);
        if (changed != 1)
            throw new WorkspaceProblemException(409, "proposal_applied", "The proposal has already been applied.");
    }

    private Guid Add(Guid workspaceId, int? baseVersion, JsonElement definition)
    {
        var id = Guid.NewGuid();
        db.Add(new DefinitionProposal
        {
            WorkspaceId = workspaceId,
            Id = id,
            BaseVersion = baseVersion,
            Definition = definition
        });
        return id;
    }

    private async Task<DefinitionProposal> PendingAsync(Guid workspaceId, Guid proposalId, CancellationToken ct)
    {
        var row = await db.Set<DefinitionProposal>()
                      .SingleOrDefaultAsync(p => p.WorkspaceId == workspaceId && p.Id == proposalId, ct)
                  ?? throw new WorkspaceProblemException(404, "proposal_not_found",
                      "The workspace proposal was not found.");
        if (row.AppliedVersion is not null)
            throw new WorkspaceProblemException(409, "proposal_applied", "The proposal has already been applied.");
        return row;
    }
}