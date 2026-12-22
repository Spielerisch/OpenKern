using Microsoft.EntityFrameworkCore;
using OpenKern.Components.WorkspacesAndDefinitions.Workspaces.Data;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.WorkspacesAndDefinitions.Workspaces.DataAccess;

internal interface IWorkspaceRepository
{
    void Add(Guid id, string creatorIssuer, string creatorSubject);
    Task<bool> ExistsAsync(Guid id, CancellationToken ct);
}

internal sealed class WorkspaceRepository(OpenKernDbContext db) : IWorkspaceRepository
{
    public void Add(Guid id, string creatorIssuer, string creatorSubject)
    {
        db.Add(new WorkspaceRecord { Id = id, CreatorIssuer = creatorIssuer, CreatorSubject = creatorSubject });
    }

    public Task<bool> ExistsAsync(Guid id, CancellationToken ct)
    {
        return db.Read<WorkspaceRecord>().AnyAsync(w => w.Id == id, ct);
    }
}