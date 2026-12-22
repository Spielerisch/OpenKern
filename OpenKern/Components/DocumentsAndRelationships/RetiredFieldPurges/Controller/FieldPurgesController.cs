using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenKern.Components.DocumentsAndRelationships.RetiredFieldPurges.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.RetiredFieldPurges.Controller;

[Authorize]
[ApiController]
[Route("api/workspaces/{workspaceId:guid}/field-purges")]
public sealed class FieldPurgesController(IFieldPurges purges) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<FieldPurgeReceipt>> RequestPurge(Guid workspaceId, RequestFieldPurge request,
        CancellationToken ct)
    {
        var (receipt, created) = await purges.RequestAsync(workspaceId, request, ct);
        return StatusCode(created ? StatusCodes.Status201Created : StatusCodes.Status200OK, receipt);
    }

    [HttpPost("{purgeId:guid}/execute")]
    public Task<FieldPurgeReceipt> Execute(Guid workspaceId, Guid purgeId, CancellationToken ct)
    {
        return purges.ExecuteAsync(workspaceId, purgeId, ct);
    }
}