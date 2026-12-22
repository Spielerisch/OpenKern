using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Pointer;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Business;

internal static class DefinitionMerge
{
    public static JsonElement Rebase(JsonElement original, JsonElement active, JsonElement proposed,
        List<DefinitionIssue> issues)
    {
        var merged = Merge(JsonNode.Parse(original.GetRawText()), JsonNode.Parse(active.GetRawText()),
            JsonNode.Parse(proposed.GetRawText()), JsonPointer.Empty, issues);
        return JsonSerializer.SerializeToElement(merged);
    }

    private static JsonNode? Merge(JsonNode? original, JsonNode? active, JsonNode? proposed,
        JsonPointer path, List<DefinitionIssue> issues)
    {
        if (JsonNode.DeepEquals(original, proposed)) return active?.DeepClone();
        if (JsonNode.DeepEquals(original, active) || JsonNode.DeepEquals(active, proposed))
            return proposed?.DeepClone();
        if (original is null && path.ToString().Split('/') is [_, "translations", ..] or [_, "views"] or
                [_, "appearance", ..] or [_, "roles", _, "documents"] or
                [_, "documentTypes", _, "actionStates" or "conditions"] or
                [_, "roles", _, "documents", _, "conditionalTransitions"] or
                [_, "documentTypes", _, "workflow", "transitions", _, "requiredFieldsWhen"])
            original = new JsonObject();
        if (active is JsonObject live && proposed is JsonObject candidate && original is JsonObject baseline)
        {
            var result = new JsonObject();
            var names = live.Select(p => p.Key).Union(candidate.Select(p => p.Key), StringComparer.Ordinal);
            foreach (var name in names)
            {
                var value = Merge(baseline[name], live[name], candidate[name], path.Combine(name), issues);
                if (value is not null) result.Add(name, value);
            }

            return result;
        }

        if (path.ToString() == "/claimMappings" && original is JsonArray baseMappings &&
            active is JsonArray liveMappings && proposed is JsonArray nextMappings)
        {
            var merged = MergeClaimMappings(baseMappings, liveMappings, nextMappings);
            if (merged is not null) return merged;
        }

        issues.Add(new DefinitionIssue("definition_conflict", path.ToString(),
            "The active definition and the proposal changed the same setting."));
        return proposed?.DeepClone();
    }

    private static JsonArray? MergeClaimMappings(JsonArray baseline, JsonArray active, JsonArray candidate)
    {
        var original = baseline.Deserialize<ClaimMapping[]>(JsonSerializerOptions.Web)!;
        var live = active.Deserialize<ClaimMapping[]>(JsonSerializerOptions.Web)!;
        var next = candidate.Deserialize<ClaimMapping[]>(JsonSerializerOptions.Web)!;
        var liveChanges = ChangedBindings(original, live);
        var proposedChanges = ChangedBindings(original, next);
        var liveRoles = live.ToLookup(m => (m.Claim, m.Value), m => m.Role);
        var nextRoles = next.ToLookup(m => (m.Claim, m.Value), m => m.Role);
        if (liveChanges.Intersect(proposedChanges).Any(key => !liveRoles[key].ToHashSet().SetEquals(nextRoles[key])))
            return null;
        var result = live.Where(m => !proposedChanges.Contains((m.Claim, m.Value)))
            .Concat(next.Where(m => proposedChanges.Contains((m.Claim, m.Value))));
        return JsonSerializer.SerializeToNode(result, JsonSerializerOptions.Web)!.AsArray();
    }

    private static HashSet<(string Claim, string Value)> ChangedBindings(ClaimMapping[] original,
        ClaimMapping[] changed)
    {
        return original.Except(changed).Concat(changed.Except(original)).Select(m => (m.Claim, m.Value)).ToHashSet();
    }
}