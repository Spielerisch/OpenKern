using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Data;
using OpenKern.Components.WorkspacesAndDefinitions.Workspaces.Data;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.WorkspacesAndDefinitions.Configuration.DataAccess;

internal sealed class DefinitionRepository(OpenKernDbContext db) : IDefinitionRepository
{
    public void Initialize(Guid workspaceId)
    {
        db.Add(new ActiveDefinitionPointer { WorkspaceId = workspaceId });
    }

    public Task<WorkspaceDefinitionSnapshot?> GetAsync(Guid workspaceId, CancellationToken ct)
    {
        return (
            from workspace in db.Read<WorkspaceRecord>()
            where workspace.Id == workspaceId
            join pointer in db.Read<ActiveDefinitionPointer>() on workspace.Id equals pointer.WorkspaceId
            join version in db.Read<DefinitionVersion>() on new { pointer.WorkspaceId, pointer.Version }
                equals new { version.WorkspaceId, Version = (int?)version.Version } into activeVersions
            from active in activeVersions.DefaultIfEmpty()
            select new WorkspaceDefinitionSnapshot(workspace.CreatorIssuer, workspace.CreatorSubject,
                pointer.Version, active.Definition)
        ).SingleOrDefaultAsync(ct);
    }

    public async Task ActivateInitialAsync(Guid workspaceId, JsonElement definition, CancellationToken ct)
    {
        // Acquire the existing pointer row before inserting the unique version.
        // Concurrent activations serialize on this row and recheck on retry.
        var changed = await db.Set<ActiveDefinitionPointer>()
            .Where(p => p.WorkspaceId == workspaceId && p.Version == null)
            .ExecuteUpdateAsync(update => update.SetProperty(p => p.Version, 1), ct);
        if (changed != 1)
            throw new WorkspaceProblemException(409, "proposal_applied", "The initial definition is already active.");

        db.Add(new DefinitionVersion { WorkspaceId = workspaceId, Version = 1, Definition = definition });
    }

    public async Task<JsonElement> GetVersionAsync(Guid workspaceId, int version, CancellationToken ct)
    {
        return await db.Read<DefinitionVersion>().Where(v => v.WorkspaceId == workspaceId && v.Version == version)
                   .Select(v => (JsonElement?)v.Definition).SingleOrDefaultAsync(ct)
               ?? throw new WorkspaceProblemException(422, "invalid_base_version",
                   "The base version does not exist in this workspace.");
    }

    public async Task<int> ActivateNextAsync(Guid workspaceId, int currentVersion, JsonElement definition,
        CancellationToken ct)
    {
        var next = checked(currentVersion + 1);
        var changed = await db.Set<ActiveDefinitionPointer>()
            .Where(p => p.WorkspaceId == workspaceId && p.Version == currentVersion)
            .ExecuteUpdateAsync(update => update.SetProperty(p => p.Version, next), ct);
        if (changed != 1)
            throw new WorkspaceProblemException(409, "definition_changed",
                "The active version changed during migration.");
        db.Add(new DefinitionVersion { WorkspaceId = workspaceId, Version = next, Definition = definition });
        return next;
    }
}