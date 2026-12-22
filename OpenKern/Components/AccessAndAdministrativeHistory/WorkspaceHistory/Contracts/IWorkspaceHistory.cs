namespace OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.Contracts;

public interface IWorkspaceHistory
{
    Task<IReadOnlyList<WorkspaceHistoryItem>> ReadAsync(Guid workspaceId, CancellationToken ct);
}