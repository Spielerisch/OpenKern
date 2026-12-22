using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;

namespace OpenKern.Components.WorkspacesAndDefinitions.Configuration.Controller;

[ApiController]
[Authorize]
[Route("api/workspaces/{workspaceId:guid}/retired-fields")]
public sealed class RetiredFieldsController(IRetiredFieldAdministration fields) : ControllerBase
{
    [HttpGet]
    public Task<IReadOnlyList<RetiredFieldInfo>> List(Guid workspaceId, CancellationToken ct)
    {
        return fields.ListAsync(workspaceId, ct);
    }

    [HttpPut("{typeId}/{fieldId}/access")]
    public Task<RetiredFieldInfo> ChangeAccess(Guid workspaceId, string typeId, string fieldId,
        RetiredFieldAccess policy, CancellationToken ct)
    {
        return fields.ChangeAccessAsync(workspaceId, typeId, fieldId, policy, ct);
    }

    [HttpPut("access")]
    public Task<RetiredFieldInfo> ChangeAccessById(Guid workspaceId, [FromQuery] string typeId,
        [FromQuery] string fieldId,
        RetiredFieldAccess policy, CancellationToken ct)
    {
        return fields.ChangeAccessAsync(workspaceId, typeId, fieldId, policy, ct);
    }
}