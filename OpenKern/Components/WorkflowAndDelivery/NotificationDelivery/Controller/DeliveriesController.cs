using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenKern.Components.WorkflowAndDelivery.NotificationDelivery.Contracts;

namespace OpenKern.Components.WorkflowAndDelivery.NotificationDelivery.Controller;

[Authorize]
[ApiController]
[Route("api/workspaces/{workspaceId:guid}/deliveries")]
public sealed class DeliveriesController(IDeliveryOperations operations) : ControllerBase
{
    [HttpGet]
    public Task<IReadOnlyList<DeliveryStatus>> List(Guid workspaceId, [FromQuery] Guid? after,
        [FromQuery] bool failedOnly, CancellationToken ct)
    {
        return operations.ListAsync(workspaceId, after, failedOnly, ct);
    }

    [HttpPost("{deliveryId:guid}/retry")]
    public Task<DeliveryStatus> Retry(Guid workspaceId, Guid deliveryId, DeliveryIntervention input,
        CancellationToken ct)
    {
        return operations.ChangeAsync(workspaceId, deliveryId, false, input.Reason, ct);
    }

    [HttpPost("{deliveryId:guid}/skip")]
    public Task<DeliveryStatus> Skip(Guid workspaceId, Guid deliveryId, DeliveryIntervention input,
        CancellationToken ct)
    {
        return operations.ChangeAsync(workspaceId, deliveryId, true, input.Reason, ct);
    }
}