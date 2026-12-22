namespace OpenKern.Components.QueriesAndExport.Views.Contracts;

public interface IWorkspaceDirectory
{
    Task<WorkspaceCatalog> ListWorkspacesAsync(string? language, CancellationToken ct);
    Task<IReadOnlyList<SharedViewEntry>> ListViewsAsync(Guid workspaceId, string? language, CancellationToken ct);
}