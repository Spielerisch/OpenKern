using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenKern.Components.QueriesAndExport.Exports.Contracts;

namespace OpenKern.Components.QueriesAndExport.Exports.Controller;

[ApiController]
[Authorize]
[Route("api/workspaces/{workspaceId:guid}/views/export.csv")]
public sealed class ViewExportsController(ICsvExports exports) : ControllerBase
{
    [HttpGet]
    public async Task Get(Guid workspaceId, [FromQuery] ExportViewRequest request, CancellationToken ct)
    {
        await foreach (var line in exports.LinesAsync(workspaceId, request, ct))
        {
            if (!Response.HasStarted)
            {
                Response.ContentType = "text/csv; charset=utf-8";
                Response.Headers.ContentDisposition = "attachment; filename=\"view.csv\"";
            }

            await Response.WriteAsync(line, ct);
            await Response.Body.FlushAsync(ct);
        }
    }
}