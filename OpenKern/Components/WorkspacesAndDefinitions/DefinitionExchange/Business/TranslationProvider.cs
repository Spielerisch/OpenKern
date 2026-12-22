using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Configuration;
using OpenKern.CrossCutting.ErrorHandling;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Business;

internal sealed class TranslationProvider(HttpClient client, IOptionsSnapshot<TranslationServiceSettings> settings)
{
    internal Service? Connection()
    {
        var options = settings.Value;
        var name = options.Provider?.Trim().ToLowerInvariant() switch
        {
            null or "" or "none" => null,
            "deepl" => "DeepL",
            "libretranslate" => "LibreTranslate",
            _ => throw InvalidSettings()
        };
        if (name is null) return null;
        if (!Uri.TryCreate(options.Endpoint, UriKind.Absolute, out var endpoint)
            || !(endpoint.Scheme == Uri.UriSchemeHttps || (endpoint.Scheme == Uri.UriSchemeHttp && endpoint.IsLoopback))
            || endpoint.UserInfo.Length > 0 || endpoint.Fragment.Length > 0 || endpoint.Query.Length > 0
            || (name == "DeepL" && string.IsNullOrWhiteSpace(options.ApiKey))
            || options.ApiKey?.Any(char.IsControl) == true)
            throw InvalidSettings();
        return new Service(name, endpoint);
    }

    internal async Task<string> TranslateAsync(Service service, string source, string? sourceLanguage,
        string targetLanguage,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, service.Endpoint);
        if (service.Name == "DeepL")
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("DeepL-Auth-Key", settings.Value.ApiKey);
            request.Content = JsonContent.Create(new DeepLRequest([source],
                sourceLanguage?.Split('-')[0].ToUpperInvariant(),
                targetLanguage.ToUpperInvariant()));
        }
        else
        {
            var form = new Dictionary<string, string>
            {
                ["q"] = source, ["source"] = sourceLanguage ?? "auto",
                ["target"] = targetLanguage, ["format"] = "text"
            };
            if (!string.IsNullOrEmpty(settings.Value.ApiKey)) form["api_key"] = settings.Value.ApiKey;
            request.Content = new FormUrlEncodedContent(form);
        }

        try
        {
            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) throw ProviderFailure();
            var suggestion = service.Name == "DeepL"
                ? (await response.Content.ReadFromJsonAsync<DeepLResponse>(ct))?.Translations?.FirstOrDefault()?.Text
                : (await response.Content.ReadFromJsonAsync<LibreResponse>(ct))?.TranslatedText;
            return string.IsNullOrWhiteSpace(suggestion) ? throw ProviderFailure() : suggestion.Trim();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new WorkspaceProblemException(504, "translation_provider_timeout",
                "The translation provider timed out.");
        }
        catch (Exception failure) when (failure is HttpRequestException or JsonException or InvalidOperationException)
        {
            throw ProviderFailure();
        }
    }

    private static WorkspaceProblemException InvalidSettings()
    {
        return new WorkspaceProblemException(503, "translation_service_misconfigured",
            "Check the installation's translation provider settings.");
    }

    private static WorkspaceProblemException ProviderFailure()
    {
        return new WorkspaceProblemException(502, "translation_provider_failed",
            "The provider could not suggest a translation. You can enter one manually.");
    }

    internal sealed record Service(string Name, Uri Endpoint);

    private sealed record DeepLRequest(
        [property: JsonInclude, JsonPropertyName("text")] string[] Text,
        [property: JsonInclude, JsonPropertyName("source_lang")]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        string? SourceLanguage,
        [property: JsonInclude, JsonPropertyName("target_lang")]
        string TargetLanguage);

    private sealed record DeepLResponse(DeepLTranslation[]? Translations);

    private sealed record DeepLTranslation(string? Text);

    private sealed record LibreResponse(string? TranslatedText);
}
