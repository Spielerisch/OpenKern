using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Controller;

[ApiController]
[Authorize]
[Route("api/workspaces/{workspaceId:guid}/proposals")]
public sealed class WorkspaceProposalController(IProposalReview review, IProposalEdits edits) : ControllerBase
{
    [HttpGet]
    public Task<PendingProposal[]> Pending(Guid workspaceId, CancellationToken ct)
    {
        return review.ListAsync(workspaceId, ct);
    }

    [HttpPost]
    public async Task<ActionResult<ProposalStaged>> Stage(Guid workspaceId, [FromBody] JsonElement definition,
        [FromQuery] int? baseVersion, CancellationToken ct)
    {
        var staged = await edits.StageAsync(workspaceId, definition, baseVersion, ct);
        return CreatedAtRoute("InspectWorkspaceProposal", new { workspaceId, proposalId = staged.ProposalId }, staged);
    }

    [HttpPost("preview")]
    [EndpointSummary("Preview a change to the active version without saving a proposal or changing permissions")]
    public Task<DefinitionChangePreview> Preview(Guid workspaceId, [FromBody] JsonElement definition,
        [FromQuery] int? baseVersion, CancellationToken ct)
    {
        return review.PreviewAsync(workspaceId, definition, baseVersion, ct);
    }

    [HttpPost("strict")]
    [EndpointSummary("Stage a proposal against the active version with permissions unchanged")]
    public async Task<ActionResult<ProposalStaged>> StageStrict(Guid workspaceId, [FromBody] JsonElement definition,
        [FromQuery] int? baseVersion, CancellationToken ct)
    {
        var staged = await edits.StageStrictAsync(workspaceId, definition, baseVersion, ct);
        return CreatedAtRoute("InspectWorkspaceProposal", new { workspaceId, proposalId = staged.ProposalId }, staged);
    }

    [HttpPut("{proposalId:guid}")]
    public Task<ProposalStaged> Replace(Guid workspaceId, Guid proposalId, [FromBody] JsonElement definition,
        CancellationToken ct)
    {
        return edits.ReplaceAsync(workspaceId, proposalId, definition, ct);
    }

    [HttpPut("{proposalId:guid}/backfills")]
    public async Task<IActionResult> SetBackfill(Guid workspaceId, Guid proposalId, FieldBackfill input, CancellationToken ct)
    {
        await edits.SetBackfillAsync(workspaceId, proposalId, input, ct);
        return NoContent();
    }

    [HttpPut("{proposalId:guid}/mappings")]
    public async Task<IActionResult> SetMappings(Guid workspaceId, Guid proposalId, [FromBody] ProposalMappings input,
        CancellationToken ct)
    {
        await edits.SetMappingsAsync(workspaceId, proposalId, input.Mappings, ct);
        return NoContent();
    }

    [HttpGet("{proposalId:guid}", Name = "InspectWorkspaceProposal")]
    public Task<ProposalPreview> Inspect(Guid workspaceId, Guid proposalId, CancellationToken ct)
    {
        return review.InspectAsync(workspaceId, proposalId, ct);
    }
}
