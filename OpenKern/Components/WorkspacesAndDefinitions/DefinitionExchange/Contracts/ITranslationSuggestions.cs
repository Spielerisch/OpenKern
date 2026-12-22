namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

public interface ITranslationSuggestions
{
    Task<TranslationAvailability> AvailabilityAsync(Guid workspaceId, CancellationToken ct);
    Task<TranslationSuggestion> SuggestAsync(Guid workspaceId, SuggestLabel request, CancellationToken ct);
}