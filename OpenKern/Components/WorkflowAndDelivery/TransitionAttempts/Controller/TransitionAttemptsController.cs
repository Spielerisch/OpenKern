using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;

namespace OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Controller;

[Authorize]
[ApiController]
[Route("api/workspaces/{workspaceId:guid}/documents/{documentId:guid}/attempts")]
public sealed class TransitionAttemptsController(IAttemptQueries attempts) : ControllerBase
{
    [HttpGet]
    public Task<IReadOnlyList<AttemptDetails>> List(Guid workspaceId, Guid documentId, CancellationToken ct)
    {
        return attempts.ListAsync(workspaceId, documentId, ct);
    }

    [HttpGet("current")]
    public async Task<ActionResult<PendingMove>> Current(Guid workspaceId, Guid documentId,
        [FromQuery] string? language, CancellationToken ct)
    {
        var pending = await attempts.CurrentAsync(workspaceId, documentId, language, ct);
        return pending is null ? NoContent() : Ok(pending);
    }

    [HttpGet("{attemptId:guid}")]
    public Task<AttemptDetails> Read(Guid workspaceId, Guid documentId, Guid attemptId, CancellationToken ct)
    {
        return attempts.GetAsync(workspaceId, documentId, attemptId, ct);
    }

    [HttpPost("{attemptId:guid}/cancel")]
    public Task<AttemptCancellationResult> Cancel(Guid workspaceId, Guid documentId, Guid attemptId,
        CancellationToken ct)
    {
        return attempts.CancelAsync(workspaceId, documentId, attemptId, ct);
    }
}