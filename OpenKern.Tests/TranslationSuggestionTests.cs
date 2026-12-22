using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    private static readonly string[] CloseLabelPath = ["documentTypes", "issue", "transitions", "close"];

    [Theory]
    [InlineData("LibreTranslate")]
    [InlineData("DeepL")]
    public async Task TranslationSuggestionIsReviewedBeforePublishing(string provider)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var service = builder.Build();
        var calls = 0;
        const string draftSource = "Complete review";
        service.MapPost("/translate", async (HttpRequest request) =>
        {
            var expectedSource = Interlocked.Increment(ref calls) == 1 ? "Close" : draftSource;
            if (provider == "LibreTranslate")
            {
                var form = await request.ReadFormAsync();
                Assert.Equal(5, form.Count);
                Assert.Equal(expectedSource, form["q"].ToString());
                Assert.Equal("en", form["source"].ToString());
                Assert.Equal("de", form["target"].ToString());
                Assert.Equal("text", form["format"].ToString());
                Assert.Equal("test-key", form["api_key"].ToString());
                Assert.False(request.Headers.ContainsKey("Authorization"));
                return Results.Json(new { translatedText = "Schließen" });
            }

            var json = await request.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(3, json.EnumerateObject().Count());
            Assert.Equal(expectedSource, Assert.Single(json.GetProperty("text").EnumerateArray()).GetString());
            Assert.Equal("EN", String(json, "source_lang"));
            Assert.Equal("DE", String(json, "target_lang"));
            Assert.Equal("DeepL-Auth-Key test-key", request.Headers.Authorization.ToString());
            return Results.Json(new { translations = new[] { new { text = "Schließen" } } });
        });
        await service.StartAsync();
        await using var host = fixture.OpenHost();
        host.StartupSettings["TranslationService:Provider"] = provider;
        host.StartupSettings["TranslationService:ApiKey"] = "test-key";
        host.StartupSettings["TranslationService:Endpoint"] = service.Urls.Single() + "/translate";
        var definition = Example("issue-tracker");
        var transitions = definition["translations"]!["de"]!["documentTypes"]!["issue"]!["transitions"]!.AsObject();
        transitions.Remove("close");
        var workspace = await Activate(host, definition);
        using var admin = host.As("Lukas", "issue-admins");
        using var reader = host.As("reviewer", "issue-reviewers");
        var labels = DefinitionUrl(workspace) + "/labels";
        var endpoint = labels + "/suggestions";
        var body = new { labelPath = CloseLabelPath, targetLanguage = "de" };
        await Error(await reader.GetAsync(endpoint), HttpStatusCode.Forbidden);
        await Error(await reader.PostAsJsonAsync(endpoint, body), HttpStatusCode.Forbidden);
        var status = await admin.GetFromJsonAsync<JsonElement>(endpoint);
        Assert.Equal(provider, String(status, "provider"));
        Assert.Single(status.EnumerateObject());
        await Error(await admin.PostAsJsonAsync(endpoint, new { labelPath = CloseLabelPath, targetLanguage = "de-u" }),
            HttpStatusCode.BadRequest, "invalid_language");
        await Error(
            await admin.PostAsJsonAsync(endpoint,
                new { labelPath = new[] { "free-form text" }, targetLanguage = "de" }),
            HttpStatusCode.NotFound, "label_not_found");
        Assert.Equal(0, calls);

        var suggestion = await Write(admin, HttpMethod.Post, endpoint, body, HttpStatusCode.OK);
        Assert.Equal("Close", String(suggestion, "source"));
        Assert.Equal("en", String(suggestion, "sourceLanguage"));
        Assert.Equal("de", String(suggestion, "targetLanguage"));
        Assert.Equal(provider, String(suggestion, "provider"));
        Assert.Equal("Schließen", String(suggestion, "suggestion"));
        var version = suggestion.GetProperty("baseVersion").GetInt32();
        Assert.Equal(1, version);

        async Task<string?> PublishedLabel(HttpClient client)
        {
            return String((await client.GetFromJsonAsync<JsonElement>(labels + "?language=de")).GetProperty("labels")
                .GetProperty("documentTypes").GetProperty("issue").GetProperty("transitions"), "close");
        }

        Assert.Equal("Close", await PublishedLabel(reader));
        transitions["close"] = "Vorgang schließen";
        definition["documentTypes"]!["issue"]!["workflow"]!["transitions"]!["close"]!["label"] = draftSource;
        var staged = await Write(admin, HttpMethod.Post, ProposalCollection(workspace) + $"?baseVersion={version}",
            definition, HttpStatusCode.Created);
        var proposal = ProposalPath(workspace, staged.GetProperty("proposalId").GetGuid());
        var request = new
        {
            labelPath = CloseLabelPath, targetLanguage = "de", proposalId = staged.GetProperty("proposalId").GetGuid()
        };
        await Error(await reader.PostAsJsonAsync(endpoint, request), HttpStatusCode.Forbidden);
        var fromDraft = await Write(admin, HttpMethod.Post, endpoint, request, HttpStatusCode.OK);
        Assert.Equal(draftSource, String(fromDraft, "source"));
        Assert.Equal("Close", await PublishedLabel(reader));
        await Write(admin, HttpMethod.Post, proposal + "/apply", new { }, HttpStatusCode.OK);
        Assert.Equal("Vorgang schließen", await PublishedLabel(reader));
        Assert.Equal(2, calls);

        using var creator = host.As("new-creator", "workspace-creators");
        using var otherCreator = host.As("another-creator", "workspace-creators");
        var initial = await Write(creator, HttpMethod.Post, "/api/workspaces", definition, HttpStatusCode.Created);
        var firstEndpoint = DefinitionUrl(initial.GetProperty("workspaceId").GetGuid()) + "/labels/suggestions";
        var firstRequest = new
        {
            labelPath = CloseLabelPath, targetLanguage = "de", proposalId = initial.GetProperty("proposalId").GetGuid()
        };
        await Error(await otherCreator.PostAsJsonAsync(firstEndpoint, firstRequest), HttpStatusCode.Forbidden);
        var firstSuggestion = await Write(creator, HttpMethod.Post, firstEndpoint, firstRequest, HttpStatusCode.OK);
        Assert.Equal(draftSource, String(firstSuggestion, "source"));
        Assert.Equal(0, firstSuggestion.GetProperty("baseVersion").GetInt32());
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task TranslationSuggestionsAreOptionalAndProviderFailuresAllowManualPublishing()
    {
        await using var host = fixture.OpenHost();
        var definition = Example("issue-tracker");
        var workspace = await Activate(host, definition);
        using var admin = host.As("Lukas", "issue-admins");
        var endpoint = DefinitionUrl(workspace) + "/labels/suggestions";
        var request = new { labelPath = CloseLabelPath, targetLanguage = "fr" };
        Assert.Null(String(await admin.GetFromJsonAsync<JsonElement>(endpoint), "provider"));
        await Error(await admin.PostAsJsonAsync(endpoint, request), HttpStatusCode.ServiceUnavailable,
            "translation_service_disabled");

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var service = builder.Build();
        service.MapPost("/translate", () => Results.Text("upstream unavailable", statusCode: 503));
        service.MapPost("/malformed", () => Results.Json(new { translatedText = "   " }));
        await service.StartAsync();
        await using var enabled = fixture.OpenHost();
        enabled.StartupSettings["TranslationService:Provider"] = "LibreTranslate";
        enabled.StartupSettings["TranslationService:Endpoint"] = service.Urls.Single() + "/translate";
        using var editor = enabled.As("Lukas", "issue-admins");
        await Error(await editor.PostAsJsonAsync(endpoint, request), HttpStatusCode.BadGateway,
            "translation_provider_failed");
        var config = enabled.Services.GetRequiredService<IConfiguration>();
        config["TranslationService:Endpoint"] = service.Urls.Single() + "/malformed";
        await Error(await editor.PostAsJsonAsync(endpoint, request), HttpStatusCode.BadGateway,
            "translation_provider_failed");
        config["TranslationService:Provider"] = "Unknown";
        await Error(await editor.PostAsJsonAsync(endpoint, request), HttpStatusCode.ServiceUnavailable,
            "translation_service_misconfigured");
        definition["translations"]!["fr"] =
            JsonNode.Parse("""{"documentTypes":{"issue":{"transitions":{"close":"Fermer"}}}}""");
        var proposal = await StageMigration(admin, workspace, definition);
        await Write(admin, HttpMethod.Post, ProposalPath(workspace, proposal) + "/apply", new { }, HttpStatusCode.OK);
        var labels = await admin.GetFromJsonAsync<JsonElement>(DefinitionUrl(workspace) + "/labels?language=fr");
        Assert.Equal("Fermer", String(labels.GetProperty("labels").GetProperty("documentTypes").GetProperty("issue")
            .GetProperty("transitions"), "close"));
    }
}
