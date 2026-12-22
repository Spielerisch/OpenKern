using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.DocumentGrants.Contracts;

namespace OpenKern.Components.AccessAndAdministrativeHistory.DocumentGrants.Controller;

[ApiController]
[Authorize]
[Route("api/workspaces/{workspaceId:guid}/documents/{documentId:guid}/read-grants")]
public sealed class DocumentReadGrantsController(IDocumentReadGrants grants) : ControllerBase
{
    [HttpPut]
    public async Task<IActionResult> Grant(Guid workspaceId, Guid documentId, [FromBody] ActorIdentity grantee,
        CancellationToken ct)
    {
        await grants.SetAsync(workspaceId, documentId, grantee, true, ct);
        return NoContent();
    }

    [HttpDelete]
    public async Task<IActionResult> Revoke(Guid workspaceId, Guid documentId, [FromBody] ActorIdentity grantee,
        CancellationToken ct)
    {
        await grants.SetAsync(workspaceId, documentId, grantee, false, ct);
        return NoContent();
    }
}