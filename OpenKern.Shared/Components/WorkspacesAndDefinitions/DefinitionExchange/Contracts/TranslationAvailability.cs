using System.Text.Json.Serialization;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

public sealed record TranslationAvailability(string? Provider);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SuggestLabel(string[] LabelPath, string TargetLanguage)
{
    public Guid? ProposalId { get; init; }
}

public sealed record TranslationSuggestion(
    int BaseVersion,
    string Provider,
    string? SourceLanguage,
    string Source,
    string TargetLanguage,
    string Suggestion);