using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Workspaces.Contracts;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Controller;

[ApiController]
[Authorize]
[Route("api/workspaces")]
public sealed class WorkspaceImportController(
    IDefinitionValidator validator,
    IWorkspaceCreation creation,
    IWorkspaceAccess access) : ControllerBase
{
    [HttpPost]
    [ProducesResponseType<WorkspaceStaged>(StatusCodes.Status201Created)]
    public async Task<ActionResult<WorkspaceStaged>> Create([FromBody] JsonElement definition, CancellationToken ct)
    {
        if (!access.CanCreate)
            return Forbid();

        var validation = validator.Validate(definition);
        if (validation.Definition is null)
        {
            var problem = ProblemDetailsFactory.CreateProblemDetails(HttpContext, 422, "Invalid workspace definition");
            problem.Extensions["code"] = "invalid_definition";
            problem.Extensions["errors"] = validation.Issues;
            return UnprocessableEntity(problem);
        }

        var staged = await creation.CreateAsync(validation.Definition!, ct);
        return CreatedAtRoute("InspectWorkspaceProposal",
            new { workspaceId = staged.WorkspaceId, proposalId = staged.ProposalId }, staged);
    }
}