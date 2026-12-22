using Microsoft.EntityFrameworkCore;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.StartupProvisioning.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.StartupProvisioning.Data;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.WorkspacesAndDefinitions.StartupProvisioning.DataAccess;

internal interface IStartupInputs
{
    Task<StartupInput> LockAsync(Guid workspaceId, CancellationToken ct);
    Task FlushStagedWorkspaceAsync(CancellationToken ct);
}

internal sealed class StartupInputs(OpenKernDbContext db, IDefinitionReader definitions) : IStartupStatus, IStartupInputs
{
    public Task FlushStagedWorkspaceAsync(CancellationToken ct) => db.SaveChangesAsync(ct);

    public async Task<StartupProposal> ReadAsync(Guid workspaceId, CancellationToken ct)
    {
        await definitions.ReadAsync(workspaceId, ct);
        return await db.Read<StartupInput>().Where(s => s.WorkspaceId == workspaceId && s.ProposalId.HasValue)
                   .Select(s => new StartupProposal(s.WorkspaceId, s.ProposalId!.Value)).SingleOrDefaultAsync(ct)
               ?? throw new WorkspaceProblemException(404, "startup_input_not_found",
                   "This workspace has no startup input.");
    }

    public async Task<StartupInput> LockAsync(Guid workspaceId, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
                                                       INSERT INTO startup_inputs (workspace_id) VALUES ({workspaceId}) ON CONFLICT (workspace_id) DO NOTHING
                                                       """, ct);
        return await db.Set<StartupInput>().FromSqlInterpolated($"""
                                                                 SELECT * FROM startup_inputs WHERE workspace_id = {workspaceId} FOR UPDATE
                                                                 """).SingleAsync(ct);
    }
}