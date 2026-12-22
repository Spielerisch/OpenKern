using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenKern.Components.DocumentsAndRelationships.ArchivedRecordErasure.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.CrossCutting.Http;

namespace OpenKern.Components.DocumentsAndRelationships.ArchivedRecordErasure.Controller;

[ApiController]
[Authorize]
[Route("api/workspaces/{workspaceId:guid}/documents/{documentId:guid}")]
public sealed class ArchivedRecordErasureController(IArchivedRecordErasure erasure) : ControllerBase
{
    [HttpPost("redact")]
    public Task<DocumentWriteResult> Redact(Guid workspaceId, Guid documentId, RedactArchivedDocument request,
        CancellationToken ct)
    {
        return erasure.RedactAsync(workspaceId, documentId, request.FieldId, request.ExpectedRevision,
            WriteRequestId.Read(Request.Headers), ct);
    }

    [HttpPost("delete")]
    public Task<DocumentWriteResult> Delete(Guid workspaceId, Guid documentId, DeleteArchivedDocument request,
        CancellationToken ct)
    {
        return erasure.DeleteAsync(workspaceId, documentId, request.ExpectedRevision,
            WriteRequestId.Read(Request.Headers), ct);
    }
}