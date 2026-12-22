using System.Text.Json;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;
using OpenKern.CrossCutting.ErrorHandling;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Business;

internal sealed class TranslationSuggestions(
    IDefinitionVersions versions,
    TranslationProvider provider,
    IProposalReview proposals) : ITranslationSuggestions
{
    public async Task<TranslationAvailability> AvailabilityAsync(Guid workspaceId, CancellationToken ct)
    {
        await versions.GetAuthorizedAsync(workspaceId, "editDefinition", ct);
        return new TranslationAvailability(provider.Connection()?.Name);
    }

    public async Task<TranslationSuggestion> SuggestAsync(Guid workspaceId, SuggestLabel request, CancellationToken ct)
    {
        var active = await versions.GetAuthorizedAsync(workspaceId, "editDefinition", ct);
        if (!LanguageTag.IsValid(request.TargetLanguage))
            throw new WorkspaceProblemException(400, "invalid_language", "Use a well-formed target language tag.");
        var connection = provider.Connection() ?? throw new WorkspaceProblemException(503,
            "translation_service_disabled", "Suggestions are turned off. You can enter a translation manually.");

        var sourceDefinition = active?.Definition;
        if (request.ProposalId is { } id)
        {
            var preview = await proposals.InspectAsync(workspaceId, id, ct);
            if (preview.AppliedVersion.HasValue)
                throw new WorkspaceProblemException(409, "proposal_applied", "Choose a pending proposal.");
            sourceDefinition = preview.Definition;
        }

        if (sourceDefinition is null)
            throw new WorkspaceProblemException(409, "definition_inactive", "Choose a staged proposal.");
        var definition = sourceDefinition.Value.Deserialize<WorkspaceDefinition>(JsonSerializerOptions.Web)!;
        var labels = DefinitionLabels.Resolve(definition, definition.DefaultLanguage);
        var source = FindLabel(labels, request.LabelPath) ?? throw new WorkspaceProblemException(404,
            "label_not_found", "This label does not exist in the selected workspace definition.");
        var suggestion =
            await provider.TranslateAsync(connection, source, definition.DefaultLanguage, request.TargetLanguage, ct);
        return new TranslationSuggestion(active?.Version ?? 0, connection.Name, definition.DefaultLanguage, source,
            request.TargetLanguage, suggestion);
    }

    private static string? FindLabel(WorkspaceLabels catalog, string[] path)
    {
        if (path.Any(string.IsNullOrEmpty)) return null;
        if (path is ["label"]) return catalog.Label;
        if (path is ["views", var view]) return catalog.Views.GetValueOrDefault(view);
        if (path is ["roles", var role]) return catalog.Roles.GetValueOrDefault(role);
        if (path is not ["documentTypes", var type, ..] || !catalog.DocumentTypes.TryGetValue(type, out var labels))
            return null;
        return path switch
        {
            [_, _, "label"] => labels.Label,
            [_, _, "fields", var id] => labels.Fields.GetValueOrDefault(id),
            [_, _, "states", var id] => labels.States.GetValueOrDefault(id),
            [_, _, "transitions", var id] => labels.Transitions.GetValueOrDefault(id),
            _ => null
        };
    }
}
