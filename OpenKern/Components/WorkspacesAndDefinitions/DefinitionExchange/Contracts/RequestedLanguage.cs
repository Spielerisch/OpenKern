using OpenKern.CrossCutting.ErrorHandling;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

internal static class RequestedLanguage
{
    internal static void RequireValid(string? language)
    {
        if (language is not null && !LanguageTag.IsValid(language))
            throw new WorkspaceProblemException(400, "invalid_language", "Use a well-formed BCP 47 language tag.");
    }
}