using Microsoft.EntityFrameworkCore;
using OpenKern.Components.WorkflowAndDelivery.Destinations.Data;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.WorkflowAndDelivery.Destinations.DataAccess;

internal interface IDestinationStore
{
    Task<WorkspaceDestinationBinding?> FindAsync(Guid workspaceId, string name, CancellationToken ct);
    Task<Dictionary<string, WorkspaceDestinationBinding>> ListAsync(Guid workspaceId, CancellationToken ct,
        string[]? names = null);
    Task<bool> BindProfileAsync(Guid workspaceId, string name, string profile, CancellationToken ct);
    Task SaveConnectionAsync(Guid workspaceId, string name, string encrypted, Guid revision, CancellationToken ct);
    Task ResetConnectionAsync(WorkspaceDestinationBinding binding, CancellationToken ct);
}

internal sealed class DestinationStore(OpenKernDbContext db) : IDestinationStore
{
    public Task<WorkspaceDestinationBinding?> FindAsync(Guid workspaceId, string name, CancellationToken ct) =>
        db.Read<WorkspaceDestinationBinding>().SingleOrDefaultAsync(b => b.WorkspaceId == workspaceId && b.Name == name, ct);

    public Task<Dictionary<string, WorkspaceDestinationBinding>> ListAsync(Guid workspaceId, CancellationToken ct,
        string[]? names = null)
    {
        var query = db.Read<WorkspaceDestinationBinding>().Where(b => b.WorkspaceId == workspaceId);
        if (names is not null) query = query.Where(b => names.Contains(b.Name));
        return query.ToDictionaryAsync(b => b.Name, ct);
    }

    public async Task<bool> BindProfileAsync(Guid workspaceId, string name, string profile, CancellationToken ct) =>
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO workspace_destination_bindings AS current (workspace_id, name, target_profile, revision)
            VALUES ({workspaceId}, {name}, {profile}, {Guid.NewGuid()})
            ON CONFLICT (workspace_id, name) DO UPDATE SET target_profile = EXCLUDED.target_profile,
                protected_connection = NULL, revision = EXCLUDED.revision
            WHERE current.target_profile IS DISTINCT FROM EXCLUDED.target_profile OR current.protected_connection IS NOT NULL
            """, ct) == 1;

    public Task SaveConnectionAsync(Guid workspaceId, string name, string encrypted, Guid revision, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO workspace_destination_bindings (workspace_id, name, protected_connection, revision)
            VALUES ({workspaceId}, {name}, {encrypted}, {revision})
            ON CONFLICT (workspace_id, name) DO UPDATE SET
                protected_connection = EXCLUDED.protected_connection, revision = EXCLUDED.revision
            """, ct);

    public Task ResetConnectionAsync(WorkspaceDestinationBinding binding, CancellationToken ct)
    {
        var query = db.Set<WorkspaceDestinationBinding>()
            .Where(b => b.WorkspaceId == binding.WorkspaceId && b.Name == binding.Name);
        if (binding.TargetProfile is null) return query.ExecuteDeleteAsync(ct);
        return query.ExecuteUpdateAsync(b => b.SetProperty(r => r.ProtectedConnection, (string?)null)
            .SetProperty(r => r.Revision, Guid.NewGuid()), ct);
    }
}
