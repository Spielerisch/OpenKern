using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenKern.Components.WorkspacesAndDefinitions.StartupProvisioning.Contracts;

namespace OpenKern.Components.WorkspacesAndDefinitions.StartupProvisioning.Controller;

[ApiController]
[Authorize]
[Route("api/workspaces/{workspaceId:guid}/startup")]
public sealed class StartupStatusController(IStartupStatus status) : ControllerBase
{
    [HttpGet]
    public Task<StartupProposal> Read(Guid workspaceId, CancellationToken ct)
    {
        return status.ReadAsync(workspaceId, ct);
    }
}