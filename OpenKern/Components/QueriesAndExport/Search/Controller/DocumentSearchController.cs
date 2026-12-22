using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenKern.Components.QueriesAndExport.Search.Contracts;

namespace OpenKern.Components.QueriesAndExport.Search.Controller;

[ApiController]
[Authorize]
[Route("api/workspaces/{workspaceId:guid}")]
public sealed class DocumentSearchController(IDocumentSearch search) : ControllerBase
{
    [HttpGet("search")]
    public Task<SearchPage> Search(Guid workspaceId, [FromQuery] SearchRequest request, CancellationToken ct)
    {
        return search.SearchAsync(workspaceId, request, ct);
    }

    [HttpGet("documents/by-number")]
    public Task<DocumentMatch> Number(Guid workspaceId, [FromQuery] string number, CancellationToken ct)
    {
        return search.FindNumberAsync(workspaceId, number, ct);
    }
}