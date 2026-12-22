using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;

namespace OpenKern.Components.WorkspacesAndDefinitions.Configuration.Controller;

[ApiController]
[Authorize]
[Route("api/workspaces/{workspaceId:guid}/definition")]
public sealed class ActiveDefinitionController(IDefinitionReader definitions) : ControllerBase
{
    [HttpGet]
    public Task<ActiveDefinition> Read(Guid workspaceId, CancellationToken ct)
    {
        return definitions.ReadAsync(workspaceId, ct);
    }

    [HttpGet("labels")]
    public Task<ActiveWorkspaceLabels> Labels(Guid workspaceId, [FromQuery] string? language, CancellationToken ct)
    {
        return definitions.ReadLabelsAsync(workspaceId, language, ct);
    }

    [HttpGet("export")]
    public async Task<JsonElement> Export(Guid workspaceId, CancellationToken ct)
    {
        return (await definitions.ReadAsync(workspaceId, ct)).Definition;
    }
}