using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Controller;

[ApiController]
[Authorize]
[Route("api/workspaces/{workspaceId:guid}/definition/labels/suggestions")]
public sealed class TranslationSuggestionsController(ITranslationSuggestions suggestions) : ControllerBase
{
    [HttpGet]
    public Task<TranslationAvailability> Availability(Guid workspaceId, CancellationToken ct)
    {
        return suggestions.AvailabilityAsync(workspaceId, ct);
    }

    [HttpPost]
    public Task<TranslationSuggestion> Suggest(Guid workspaceId, [FromBody] SuggestLabel request, CancellationToken ct)
    {
        return suggestions.SuggestAsync(workspaceId, request, ct);
    }
}