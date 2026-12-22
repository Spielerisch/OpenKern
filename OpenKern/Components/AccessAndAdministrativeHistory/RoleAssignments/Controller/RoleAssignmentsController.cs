using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenKern.Components.AccessAndAdministrativeHistory.RoleAssignments.Contracts;

namespace OpenKern.Components.AccessAndAdministrativeHistory.RoleAssignments.Controller;

[ApiController]
[Authorize]
[Route("api/workspaces/{workspaceId:guid}/role-assignments")]
public sealed class RoleAssignmentsController(IRoleAssignments assignments) : ControllerBase
{
    [HttpGet]
    public Task<IReadOnlyList<RoleAssignment>> List(Guid workspaceId, CancellationToken ct)
    {
        return assignments.ListAsync(workspaceId, ct);
    }

    [HttpPut]
    public async Task<IActionResult> Grant(Guid workspaceId, RoleAssignment assignment, CancellationToken ct)
    {
        await assignments.SetAsync(workspaceId, assignment, true, ct);
        return NoContent();
    }

    [HttpDelete]
    public async Task<IActionResult> Revoke(Guid workspaceId, RoleAssignment assignment, CancellationToken ct)
    {
        await assignments.SetAsync(workspaceId, assignment, false, ct);
        return NoContent();
    }
}