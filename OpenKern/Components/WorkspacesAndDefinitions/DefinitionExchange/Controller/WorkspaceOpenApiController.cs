using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Controller;

[ApiController]
[Authorize]
[Route("api/workspaces/{workspaceId:guid}/openapi.json")]
public sealed class WorkspaceOpenApiController(IWorkspaceOpenApi schema) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("Get the document API for the active workspace definition")]
    [EndpointDescription("Requires readDefinition. The OpenAPI 3.1 response describes the document types, fields and document operations for this workspace.")]
    public Task<JsonObject> Read(Guid workspaceId, CancellationToken ct)
    {
        return schema.ReadAsync(workspaceId, $"{Request.PathBase}/api/workspaces/{workspaceId:D}", ct);
    }
}
