using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Business;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Workspaces.Contracts;

namespace OpenKern.Client.Components.WorkspacesAndDefinitions.DefinitionProposals.DataAccess;

internal sealed class InitialProposalClient(HttpClient api)
{
    internal static string Path(Guid workspace, Guid proposal)
    {
        return $"workspaces/{workspace:D}/proposals/{proposal:D}";
    }

    internal async Task<WorkspaceStaged> StageAsync(JsonObject definition, CancellationToken ct)
    {
        using var content = new StringContent(definition.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await api.PostAsync("workspaces", content, ct);
        await CheckAsync(response, ct);
        return await response.Content.ReadFromJsonAsync(DraftJson.Default.WorkspaceStaged, ct) ??
               throw new JsonException();
    }

    internal async Task ReplaceAsync(Guid workspace, Guid proposal, JsonObject definition, string revision,
        CancellationToken ct)
    {
        await WriteReviewed(HttpMethod.Put, Path(workspace, proposal), definition.ToJsonString(), revision, ct);
    }

    internal async Task<ProposalPreview> PreviewAsync(Guid workspace, Guid proposal, CancellationToken ct)
    {
        return await api.GetFromJsonAsync(Path(workspace, proposal), DraftJson.Default.ProposalPreview, ct) ??
               throw new JsonException();
    }

    internal async Task<ActiveDefinition> ActiveAsync(Guid workspace, CancellationToken ct)
    {
        return await api.GetFromJsonAsync($"workspaces/{workspace:D}/definition", DraftJson.Default.ActiveDefinition,
            ct) ?? throw new JsonException();
    }

    internal Task<byte[]> OpenApiAsync(Guid workspace, CancellationToken ct)
    {
        return api.GetByteArrayAsync($"workspaces/{workspace:D}/openapi.json", ct);
    }

    internal async Task<PendingProposal[]> PendingAsync(Guid workspace, CancellationToken ct)
    {
        return await api.GetFromJsonAsync($"workspaces/{workspace:D}/proposals", DraftJson.Default.PendingProposalArray,
            ct) ?? [];
    }

    internal async Task<ProposalStaged> StageChangeAsync(Guid workspace, int version, JsonObject draft,
        CancellationToken ct)
    {
        using var content = new StringContent(draft.ToJsonString(), Encoding.UTF8, "application/json");
        using var response =
            await api.PostAsync($"workspaces/{workspace:D}/proposals?baseVersion={version}", content, ct);
        await CheckAsync(response, ct);
        return await response.Content.ReadFromJsonAsync(DraftJson.Default.ProposalStaged, ct) ??
               throw new JsonException();
    }

    internal Task ApplyAsync(Guid workspace, ProposalPreview proposal, CancellationToken ct)
    {
        return WriteReviewed(HttpMethod.Post, Path(workspace, proposal.ProposalId) + "/apply", "{}", proposal.Revision,
            ct);
    }

    internal Task BackfillAsync(Guid workspace, ProposalPreview proposal, FieldBackfill fill, CancellationToken ct)
    {
        return WriteReviewed(HttpMethod.Put, Path(workspace, proposal.ProposalId) + "/backfills",
            JsonSerializer.Serialize(fill, DraftJson.Default.FieldBackfill), proposal.Revision, ct);
    }

    internal Task MappingsAsync(Guid workspace, ProposalPreview proposal, StateMapping[] mappings, CancellationToken ct)
    {
        var body = new JsonObject
            { ["mappings"] = JsonSerializer.SerializeToNode(mappings, DraftJson.Default.StateMappingArray) };
        return WriteReviewed(HttpMethod.Put, Path(workspace, proposal.ProposalId) + "/mappings", body.ToJsonString(),
            proposal.Revision, ct);
    }

    private async Task WriteReviewed(HttpMethod method, string path, string body, string revision, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.IfMatch.ParseAdd($"\"{revision}\"");
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await api.SendAsync(request, ct);
        await CheckAsync(response, ct);
    }

    internal async Task<string?> ProviderAsync(Guid workspace, CancellationToken ct)
    {
        return (await api.GetFromJsonAsync($"workspaces/{workspace:D}/definition/labels/suggestions",
            DraftJson.Default.TranslationAvailability, ct))?.Provider;
    }

    internal async Task<TranslationSuggestion> SuggestAsync(Guid workspace, SuggestLabel input, CancellationToken ct)
    {
        using var response = await api.PostAsJsonAsync($"workspaces/{workspace:D}/definition/labels/suggestions", input,
            DraftJson.Default.SuggestLabel, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(DraftJson.Default.TranslationSuggestion, ct) ??
               throw new JsonException();
    }

    private static async Task CheckAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        DraftProblem? problem = null;
        if (response.Content.Headers.ContentType?.MediaType?.EndsWith("json", StringComparison.OrdinalIgnoreCase) ==
            true)
            try
            {
                problem = await response.Content.ReadFromJsonAsync(DraftJson.Default.DraftProblem, ct);
            }
            catch (JsonException)
            {
            }

        Exception failure = response.StatusCode == HttpStatusCode.UnprocessableEntity
            ? new DraftValidationException(problem?.Errors ?? [])
            : new HttpRequestException(problem?.Detail ?? response.ReasonPhrase, null, response.StatusCode);
        if (problem?.TraceId is { } trace) failure.Data["traceId"] = trace;
        if (problem?.Code is { } code) failure.Data["code"] = code;
        throw failure;
    }
}

internal sealed record DraftProblem(DefinitionIssue[]? Errors)
{
    public string? Code { get; init; }
    public string? TraceId { get; init; }
    public string? Detail { get; init; }
}

internal sealed class DraftValidationException(IReadOnlyList<DefinitionIssue> issues) : Exception
{
    internal IReadOnlyList<DefinitionIssue> Issues => issues;
}

internal static class DraftDefinition
{
    internal static JsonObject Blank(string name)
    {
        return new JsonObject
        {
            ["label"] = name, ["documentTypes"] = new JsonObject(), ["roles"] = new JsonObject(),
            ["claimMappings"] = new JsonArray()
        };
    }

    internal static bool HasAdministratorMapping(JsonObject draft)
    {
        var roles = draft["roles"]!.AsObject();
        var mappings = draft["claimMappings"]!.AsArray().OfType<JsonObject>();
        foreach (var claim in mappings.GroupBy(m => ((string?)m["claim"], (string?)m["value"])))
        {
            var actions = claim.SelectMany(m => roles[(string)m["role"]!]?["workspaceActions"] as JsonArray ?? [])
                .Select(action => (string?)action).ToHashSet(StringComparer.Ordinal);
            if (actions.Contains("manageRoles") && actions.Contains("assignRoles")) return true;
        }

        return false;
    }

    internal static IReadOnlyList<DefinitionIssue> Validate(JsonObject draft)
    {
        var issues = new List<DefinitionIssue>();
        if (string.IsNullOrWhiteSpace((string?)draft["label"]))
            issues.Add(new DefinitionIssue("missing_label", "/label", "Enter a workspace name."));
        if (draft["documentTypes"]!.AsObject().Count == 0)
            issues.Add(new DefinitionIssue("missing_types", "/documentTypes", "Add a document type."));
        if (draft["roles"]!.AsObject().Count == 0)
            issues.Add(new DefinitionIssue("missing_roles", "/roles", "Add a role."));
        var element = JsonSerializer.SerializeToElement(draft, DraftJson.Default.JsonObject);
        issues.AddRange(PortableDefinitionJson.Validate(element));
        issues.AddRange(DefinitionReferences.Validate(element.Deserialize(DraftJson.Default.WorkspaceDefinition)!));
        return issues;
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(ActiveDefinition))]
[JsonSerializable(typeof(PendingProposal[]))]
[JsonSerializable(typeof(ProposalStaged))]
[JsonSerializable(typeof(StateMapping[]))]
[JsonSerializable(typeof(FieldBackfill))]
[JsonSerializable(typeof(SuggestLabel))]
[JsonSerializable(typeof(TranslationSuggestion))]
[JsonSerializable(typeof(TranslationAvailability))]
[JsonSerializable(typeof(WorkspaceStaged))]
[JsonSerializable(typeof(ProposalPreview))]
[JsonSerializable(typeof(WorkspaceDefinition))]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(DraftProblem))]
internal partial class DraftJson : JsonSerializerContext;
