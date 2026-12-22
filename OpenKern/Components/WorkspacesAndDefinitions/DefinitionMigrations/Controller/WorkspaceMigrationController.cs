using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionMigrations.Contracts;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionMigrations.Controller;

[ApiController]
[Authorize]
[Route("api/workspaces/{workspaceId:guid}/proposals/{proposalId:guid}/apply")]
public sealed class WorkspaceMigrationController(IMigrationApplication migration) : ControllerBase
{
    [HttpPost]
    public Task<WorkspaceActivated> Apply(
        Guid workspaceId, Guid proposalId, [FromBody] InitialActivation request, CancellationToken ct)
    {
        return migration.ApplyAsync(workspaceId, proposalId, request.Mappings, ct);
    }
}