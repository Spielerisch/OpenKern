using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Relationships.Contracts;
using OpenKern.CrossCutting.Http;

namespace OpenKern.Components.DocumentsAndRelationships.Relationships.Controller;

[ApiController]
[Authorize]
[Route("api/workspaces/{workspaceId:guid}/documents/{targetId:guid}/incoming")]
public sealed class IncomingRelationshipsController(IIncomingRelationships relationships) : ControllerBase
{
    [HttpGet("relationships")]
    public Task<IncomingRelationship[]> Discover(Guid workspaceId, Guid targetId, string? language,
        CancellationToken ct)
    {
        return relationships.DiscoverAsync(workspaceId, targetId, language, ct);
    }

    [HttpGet]
    public Task<IncomingDocumentPage> List(Guid workspaceId, Guid targetId, [FromQuery] IncomingListQuery query,
        CancellationToken ct)
    {
        return relationships.ListAsync(workspaceId, targetId, query.OwnerType, query.Field, query.Offset, query.Limit,
            ct, query.Candidates, query.Text);
    }

    [HttpPost("move")]
    public Task<DocumentWriteResult> Move(Guid workspaceId, Guid targetId, MoveReferenceRequest request,
        CancellationToken ct)
    {
        return relationships.MoveAsync(workspaceId, targetId, request, WriteRequestId.Read(Request.Headers), ct);
    }

    [HttpPost("add")]
    public Task<DocumentWriteResult> Add(Guid workspaceId, Guid targetId, LinkMembershipRequest request,
        CancellationToken ct)
    {
        return relationships.SetMembershipAsync(workspaceId, targetId, request, true,
            WriteRequestId.Read(Request.Headers), ct);
    }

    [HttpPost("remove")]
    public Task<DocumentWriteResult> Remove(Guid workspaceId, Guid targetId, LinkMembershipRequest request,
        CancellationToken ct)
    {
        return relationships.SetMembershipAsync(workspaceId, targetId, request, false,
            WriteRequestId.Read(Request.Headers), ct);
    }
}