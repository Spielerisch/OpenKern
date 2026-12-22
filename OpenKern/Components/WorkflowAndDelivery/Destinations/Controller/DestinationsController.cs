using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenKern.Components.WorkflowAndDelivery.Destinations.Contracts;

namespace OpenKern.Components.WorkflowAndDelivery.Destinations.Controller;

[Authorize]
[ApiController]
[Route("api/workspaces/{workspaceId:guid}/destinations")]
public sealed class DestinationsController(IDestinationAdministration bindings) : ControllerBase
{
    [HttpGet]
    public Task<IReadOnlyList<BoundDestination>> List(Guid workspaceId, CancellationToken ct)
    {
        return bindings.ListAsync(workspaceId, ct);
    }

    [HttpGet("connections")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<IReadOnlyList<DestinationConnection>> Connections(Guid workspaceId, CancellationToken ct) =>
        bindings.ConnectionsAsync(workspaceId, ct);

    [HttpPut("connections")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<DestinationConnection> Save(Guid workspaceId, SaveConnection input, CancellationToken ct) =>
        bindings.SaveAsync(workspaceId, input, ct);

    [HttpPost("connections/reset")]
    public async Task<IActionResult> Reset(Guid workspaceId, ResetConnection input, CancellationToken ct)
    {
        await bindings.ResetAsync(workspaceId, input, ct);
        return NoContent();
    }

    [HttpPut]
    public Task<BoundDestination> Bind(Guid workspaceId, BindDestination binding, CancellationToken ct)
    {
        return bindings.BindAsync(workspaceId, binding, ct);
    }
}