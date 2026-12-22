using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Data;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.WorkspacesAndDefinitions.Configuration.DataAccess;

internal sealed class RetiredFields(OpenKernDbContext db) : IRetiredFields
{
    private static readonly Expression<Func<RetiredField, RetiredFieldInfo>> Project = f =>
        new RetiredFieldInfo(f.TypeId, f.FieldId, f.Label, f.ReadRoles, f.TargetType, f.RetiredVersion, f.PurgedAt)
        {
            OnTargetDelete = f.OnTargetDelete, ShowRestrictedIds = f.ShowRestrictedIds,
            ReadStates = f.ReadStates ?? Array.Empty<string>()
        };

    public async Task<IReadOnlyList<string>> KnownWorkflowStatesAsync(Guid workspaceId, string typeId,
        CancellationToken ct)
    {
        return await db.Database.SqlQuery<string>($"""
                                                   SELECT DISTINCT s.id AS "Value" FROM definition_versions v
                                                   CROSS JOIN LATERAL jsonb_object_keys(v.definition -> 'documentTypes' -> {typeId} -> 'workflow' -> 'states') AS s(id)
                                                   WHERE v.workspace_id = {workspaceId}
                                                   """).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<RetiredFieldInfo>> ListAsync(Guid workspaceId, CancellationToken ct)
    {
        return await db.Read<RetiredField>().Where(f => f.WorkspaceId == workspaceId)
            .OrderBy(f => f.TypeId).ThenBy(f => f.FieldId).Select(Project).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<RetiredFieldInfo>> ForTypeAsync(Guid workspaceId, string typeId,
        CancellationToken ct)
    {
        return await db.Read<RetiredField>()
            .Where(f => f.WorkspaceId == workspaceId && f.TypeId == typeId && f.PurgedAt == null)
            .Select(Project).ToListAsync(ct);
    }

    public Task<RetiredFieldInfo?> FindAsync(Guid workspaceId, string typeId, string fieldId, CancellationToken ct)
    {
        return Match(workspaceId, typeId, fieldId).AsNoTracking().Select(Project).SingleOrDefaultAsync(ct);
    }

    public void Add(Guid workspaceId, RetiredFieldInfo field)
    {
        db.Add(new RetiredField
        {
            WorkspaceId = workspaceId, TypeId = field.TypeId, FieldId = field.FieldId, Label = field.Label,
            ReadRoles = field.ReadRoles, TargetType = field.TargetType, OnTargetDelete = field.OnTargetDelete,
            ShowRestrictedIds = field.ShowRestrictedIds,
            RetiredVersion = field.RetiredVersion, ReadStates = field.ReadStates
        });
    }

    public Task SetAccessAsync(Guid workspaceId, string typeId, string fieldId, string[] roles, string[] states,
        bool showRestrictedIds, CancellationToken ct)
    {
        return Match(workspaceId, typeId, fieldId).ExecuteUpdateAsync(update => update
            .SetProperty(f => f.ReadRoles, roles)
            .SetProperty(f => f.ReadStates, states).SetProperty(f => f.ShowRestrictedIds, showRestrictedIds), ct);
    }

    public Task MarkPurgedAsync(Guid workspaceId, string typeId, string fieldId, DateTimeOffset at,
        CancellationToken ct)
    {
        return Match(workspaceId, typeId, fieldId)
            .ExecuteUpdateAsync(update => update.SetProperty(f => f.PurgedAt, at), ct);
    }

    private IQueryable<RetiredField> Match(Guid workspaceId, string typeId, string fieldId)
    {
        return db.Set<RetiredField>()
            .Where(f => f.WorkspaceId == workspaceId && f.TypeId == typeId && f.FieldId == fieldId);
    }
}