using Microsoft.EntityFrameworkCore;
using OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.Data;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.DataAccess;

internal sealed class WorkspaceHistoryReader(SerializableWrite transaction) : IWorkspaceHistory
{
    public Task<IReadOnlyList<WorkspaceHistoryItem>> ReadAsync(Guid workspaceId, CancellationToken ct)
    {
        return transaction.RunAsync<WorkspaceHistoryQuery, IReadOnlyList<WorkspaceHistoryItem>>(
            (query, token) => query.ReadAsync(workspaceId, token), ct);
    }
}

internal sealed class WorkspaceHistoryQuery(OpenKernDbContext db, IDefinitionVersions versions)
{
    public async Task<IReadOnlyList<WorkspaceHistoryItem>> ReadAsync(Guid workspaceId, CancellationToken ct)
    {
        _ = await versions.GetAuthorizedAsync(workspaceId, "readWorkspaceHistory", ct)
            ?? throw new WorkspaceProblemException(409, "definition_inactive",
                "The workspace has no active definition.");
        return await db.Read<WorkspaceAuditEntry>().Where(e => e.WorkspaceId == workspaceId)
            .OrderBy(e => e.RecordedAt).ThenBy(e => e.Id)
            .Select(e => new WorkspaceHistoryItem(e.Id, e.Action, e.Version, e.ProposalId, e.DocumentId,
                e.TypeId, e.FieldId, e.PurgeRequestId, e.ActorIssuer, e.ActorSubject,
                e.TargetIssuer, e.TargetSubject, e.RecordedAt, e.PreviousReadRoles, e.ReadRoles)
            {
                DocumentNumber = e.DocumentNumber, RoleId = e.RoleId, Delivery = e.Delivery,
                PreviousReadStates = e.PreviousReadStates, ReadStates = e.ReadStates,
                PreviousShowRestrictedIds = e.PreviousShowRestrictedIds, ShowRestrictedIds = e.ShowRestrictedIds
            }).ToListAsync(ct);
    }
}