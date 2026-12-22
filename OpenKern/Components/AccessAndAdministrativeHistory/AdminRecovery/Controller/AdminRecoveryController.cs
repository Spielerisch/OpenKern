using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenKern.Components.AccessAndAdministrativeHistory.AdminRecovery.Contracts;

namespace OpenKern.Components.AccessAndAdministrativeHistory.AdminRecovery.Controller;

[ApiController]
[Authorize]
[Route("api/workspaces/{workspaceId:guid}/admin-recovery")]
public sealed class AdminRecoveryController(IAdminRecovery recovery) : ControllerBase
{
    [HttpGet]
    public Task<AdminRecoveryStatus> Inspect(Guid workspaceId, CancellationToken ct)
    {
        return recovery.InspectAsync(workspaceId, ct);
    }

    [HttpPost]
    public Task<RecoveredAdminMapping> Repair(Guid workspaceId, RepairAdminMapping request, CancellationToken ct)
    {
        return recovery.RepairAsync(workspaceId, request, ct);
    }
}