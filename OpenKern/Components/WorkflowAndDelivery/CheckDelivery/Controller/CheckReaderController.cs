using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;

namespace OpenKern.Components.WorkflowAndDelivery.CheckDelivery.Controller;

[Authorize]
[ApiController]
[Route("api/workspaces/{workspaceId:guid}/checks/{checkId:guid}")]
public sealed class CheckReaderController(ICheckReader checks) : ControllerBase
{
    [HttpGet]
    [ApiExplorerSettings(GroupName = "external")]
    [EndpointSummary("Read the proposed transition for a pending check")]
    [EndpointDescription("Use the receiver's access token with document read permission. Its sub must match the destination's receiver subject, and its iss must match the receiver issuer when configured. The response includes only fields this identity can read.")]
    [ProducesResponseType<ProposedCheck>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<ProposedCheck> Read(Guid workspaceId, Guid checkId, CancellationToken ct)
    {
        return checks.GetAsync(workspaceId, checkId, ct);
    }
}
