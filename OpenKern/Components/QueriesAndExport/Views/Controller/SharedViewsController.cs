using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenKern.Components.QueriesAndExport.Views.Contracts;

namespace OpenKern.Components.QueriesAndExport.Views.Controller;

[ApiController]
[Authorize]
[Route("api/workspaces/{workspaceId:guid}/views")]
public sealed class SharedViewsController(ISharedViews views) : ControllerBase
{
    [HttpGet("/api/workspaces")]
    public Task<WorkspaceCatalog> Workspaces([FromQuery] string? language, CancellationToken ct)
    {
        return views.ListWorkspacesAsync(language, ct);
    }

    [HttpGet]
    public Task<IReadOnlyList<SharedViewEntry>> List(Guid workspaceId, [FromQuery] string? language,
        CancellationToken ct)
    {
        return views.ListViewsAsync(workspaceId, language, ct);
    }

    [HttpPost("query")]
    public Task<ViewPage> Query(Guid workspaceId, [FromBody] DocumentTableQuery table, CancellationToken ct,
        [FromQuery] int offset = 0, [FromQuery] int limit = 50, [FromQuery] string? language = null, [FromQuery] string? text = null)
    {
        return views.TableAsync(workspaceId, table, offset, limit, language, ct, text);
    }

    [HttpGet("run")]
    public Task<ViewPage> Run(Guid workspaceId, [FromQuery] SharedViewRequest request, CancellationToken ct)
    {
        return views.RunAsync(workspaceId, request, ct);
    }
}