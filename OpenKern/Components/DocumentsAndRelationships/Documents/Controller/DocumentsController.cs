using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenKern.Components.DocumentsAndRelationships.DocumentHistory.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.CrossCutting.Http;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.Controller;

[ApiController]
[Authorize]
[Route("api/workspaces/{workspaceId:guid}/documents")]
public sealed class DocumentsController(IDocuments documents) : ControllerBase
{
    private static readonly JsonElement NoEdits = JsonSerializer.SerializeToElement(new Dictionary<string, string>());

    [HttpGet("types")]
    public Task<DocumentTypeEntry[]> Types(Guid workspaceId, [FromQuery] string? language, CancellationToken ct)
    {
        return documents.TypesAsync(workspaceId, language, ct);
    }

    [HttpGet]
    [ApiExplorerSettings(GroupName = "documents")]
    public Task<DocumentCollection> List(Guid workspaceId, [FromQuery] DocumentCollectionRequest query,
        CancellationToken ct)
    {
        return documents.ListAsync(workspaceId, query.TypeId, query.States, query.Offset, query.Limit, query.Language,
            ct, query.Text, query.ReferenceText);
    }

    [HttpGet("archive")]
    public Task<ArchivePage> ArchivePage(Guid workspaceId, CancellationToken ct, string? typeId = null, int offset = 0,
        int limit = 50, string? language = null, string? text = null)
    {
        return documents.ArchivePageAsync(workspaceId, typeId, offset, limit, language, ct, text);
    }

    [HttpGet("{documentId:guid}/restore-form")]
    public Task<DocumentRestoreForm> RestoreForm(Guid workspaceId, Guid documentId, string? state, string? language,
        CancellationToken ct)
    {
        return documents.RestoreFormAsync(workspaceId, documentId, state, language, ct);
    }

    [HttpPost("create-form")]
    public Task<DocumentCreateForm> CreateForm(Guid workspaceId, CreateDocument proposed, [FromQuery] string? language,
        CancellationToken ct)
    {
        return documents.CreateFormAsync(workspaceId, proposed, language, ct);
    }

    [HttpPost]
    [ApiExplorerSettings(GroupName = "documents")]
    [ProducesResponseType<DocumentWriteResult>(StatusCodes.Status201Created)]
    public async Task<ActionResult<DocumentWriteResult>> Create(Guid workspaceId, CreateDocument request,
        CancellationToken ct)
    {
        var result = await documents.CreateAsync(workspaceId, request.TypeId, request.Fields, RequestKey(), ct);
        return CreatedAtRoute("ReadDocument", new { workspaceId, documentId = result.DocumentId }, result);
    }

    [HttpPatch("{documentId:guid}")]
    [ApiExplorerSettings(GroupName = "documents")]
    public Task<DocumentWriteResult> Edit(Guid workspaceId, Guid documentId, EditDocument request, CancellationToken ct)
    {
        return documents.EditAsync(workspaceId, documentId, request.Fields, request.ExpectedRevision, RequestKey(), ct);
    }

    [HttpPost("{documentId:guid}/archive")]
    public Task<DocumentWriteResult> Archive(Guid workspaceId, Guid documentId, ArchiveDocument request,
        CancellationToken ct)
    {
        return documents.ArchiveAsync(workspaceId, documentId, request.ExpectedRevision, RequestKey(), ct);
    }

    [HttpPost("{documentId:guid}/restore")]
    public Task<DocumentWriteResult> Restore(Guid workspaceId, Guid documentId, RestoreDocument request,
        CancellationToken ct)
    {
        var fields = request.Fields.ValueKind == JsonValueKind.Undefined ? NoEdits : request.Fields;
        return documents.RestoreAsync(workspaceId, documentId, request.State, fields, request.ExpectedRevision,
            RequestKey(), ct);
    }

    [HttpPost("{documentId:guid}/transitions/{transition}")]
    public async Task<ActionResult<DocumentWriteResult>> Transition(Guid workspaceId, Guid documentId,
        string transition,
        RunTransition request, CancellationToken ct)
    {
        var fields = request.Fields.ValueKind == JsonValueKind.Undefined ? NoEdits : request.Fields;
        var result = await documents.TransitionAsync(workspaceId, documentId, transition, fields,
            request.ExpectedRevision, RequestKey(), ct);
        return StatusCode(result.Status, result);
    }

    [HttpPost("{documentId:guid}/transitions")]
    public Task<ActionResult<DocumentWriteResult>> TransitionById(Guid workspaceId, Guid documentId,
        [FromQuery] string transition, RunTransition request, CancellationToken ct)
    {
        return Transition(workspaceId, documentId, transition, request, ct);
    }

    [HttpGet("{documentId:guid}", Name = "ReadDocument")]
    [ApiExplorerSettings(GroupName = "documents")]
    public Task<DocumentView> Read(Guid workspaceId, Guid documentId, [FromQuery] string? language,
        CancellationToken ct)
    {
        return documents.ReadAsync(workspaceId, documentId, language, ct);
    }

    [HttpGet("{documentId:guid}/history")]
    public Task<IReadOnlyList<DocumentRevision>> History(Guid workspaceId, Guid documentId, CancellationToken ct)
    {
        return documents.HistoryAsync(workspaceId, documentId, ct);
    }

    [HttpGet("{documentId:guid}/history/page")]
    public Task<DocumentHistoryPage> HistoryPage(Guid workspaceId, Guid documentId, CancellationToken ct,
        long? before = null, int limit = 20, long? revision = null, string? language = null)
    {
        return documents.HistoryPageAsync(workspaceId, documentId, before, limit, revision, language, ct);
    }

    [HttpGet("{documentId:guid}/revisions/{revision:long}")]
    [ApiExplorerSettings(GroupName = "external")]
    [EndpointSummary("Read the exact document revision from a notification")]
    [EndpointDescription("Use a service access token with document and history read permissions. Current field permissions apply.")]
    public Task<DocumentRevision> Revision(Guid workspaceId, Guid documentId, long revision, CancellationToken ct)
    {
        return documents.RevisionAsync(workspaceId, documentId, revision, ct);
    }

    private Guid? RequestKey()
    {
        return WriteRequestId.Read(Request.Headers);
    }
}
