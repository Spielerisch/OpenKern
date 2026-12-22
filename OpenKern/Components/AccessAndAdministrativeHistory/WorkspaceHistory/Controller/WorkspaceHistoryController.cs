using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.Contracts;

namespace OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.Controller;

[ApiController]
[Authorize]
[Route("api/workspaces/{workspaceId:guid}/history")]
public sealed class WorkspaceHistoryController(IWorkspaceHistory history) : ControllerBase
{
    [HttpGet]
    public Task<IReadOnlyList<WorkspaceHistoryItem>> Read(Guid workspaceId, CancellationToken ct)
    {
        return history.ReadAsync(workspaceId, ct);
    }
}