using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenKern.Client.Components.WorkspacesAndDefinitions.DefinitionProposals.Components;

internal static class SetupJson
{
    internal static JsonObject Map(JsonNode? parent, string key)
    {
        return parent?[key] as JsonObject ?? new JsonObject();
    }

    internal static JsonObject Ensure(JsonNode parent, string key)
    {
        return (parent[key] ??= new JsonObject()).AsObject();
    }

    internal static string Text(JsonNode? parent, string key)
    {
        return (string?)parent?[key] ?? "";
    }

    internal static string Label(JsonNode? map, string key)
    {
        return map?[key] is JsonObject node ? Text(node, "label") : map?[key]?.ToString() ?? key;
    }

    internal static IEnumerable<(string Id, string Label)> Options(IEnumerable<KeyValuePair<string, JsonNode?>> map)
    {
        return map.Select(p => (p.Key, p.Value is JsonObject ? Text(p.Value, "label") : p.Value?.ToString() ?? p.Key));
    }

    internal static string[] Names(JsonNode? node)
    {
        return node is JsonArray values ? values.Select(x => x!.GetValue<string>()).ToArray() : [];
    }

    internal static IEnumerable<(string Id, string Label)> PolicyStates(JsonNode? type, bool includeHistorical)
    {
        var active = Options(Map(type?["workflow"], "states"));
        return includeHistorical
            ? active.Concat(Names(type?["historicalStates"]).Select(id => (id, $"{id} (archived)")))
            : active;
    }

    internal static string[] StateOrder(JsonNode? flow)
    {
        var states = Map(flow, "states");
        return Names(flow?["stateOrder"]).Where(states.ContainsKey).Concat(states.Select(p => p.Key)).Distinct()
            .ToArray();
    }

    internal static JsonObject ReadStudioDefinition(JsonElement source, JsonObject? active = null)
    {
        var definition = JsonNode.Parse(source.GetRawText())!.AsObject();
        foreach (var (typeId, type) in Map(definition, "documentTypes"))
        {
            if (type?["workflow"] is not JsonObject flow || flow["states"] is not JsonObject states) continue;

            // JSONB does not preserve key order. Start with the live board's order once,
            // then let the local draft retain insertions without adding a portable stateOrder.
            var sources = Map(flow, "transitions").Select(p => Text(p.Value, "from")).ToHashSet();
            var boardOrder = states.Select(p => p.Key).OrderBy(id => id != Text(flow, "initialState"))
                .ThenBy(id => !sources.Contains(id)).ThenBy(id => id, StringComparer.Ordinal);
            var inherited = StateOrder(active?["documentTypes"]?[typeId]?["workflow"]);
            var order = Names(flow["stateOrder"]).Concat(inherited).Where(states.ContainsKey).Concat(boardOrder)
                .Distinct();
            var ordered = new JsonObject();
            foreach (var id in order) ordered[id] = states[id]?.DeepClone();
            flow["states"] = ordered;
        }

        return definition;
    }

    // Compare the entire JSON so a new or unrecognized setting defaults to full review.
    // DraftViews also edits navigation icons and removes translations when deleting a view.
    internal static bool OnlyViewChanges(JsonObject active, JsonObject draft)
    {
        return Allowed([], active, draft);

        bool Allowed(string[] path, JsonNode? before, JsonNode? after)
        {
            if (path is ["views", _] or ["appearance", "navigation", _] or ["translations", _, "views", _])
            {
                var id = path[^1];
                return (before is not null || after is not null) &&
                       (before is null || active["views"]?[id] is JsonObject) &&
                       (after is null || draft["views"]?[id] is JsonObject);
            }
            if (path is not ([] or ["views"] or ["appearance"] or ["appearance", "navigation"] or
                ["translations"] or ["translations", _] or ["translations", _, "views"]))
                return false;
            if (before is not (null or JsonObject) || after is not (null or JsonObject)) return false;

            var left = before as JsonObject ?? new JsonObject();
            var right = after as JsonObject ?? new JsonObject();
            var changed = left.Select(p => p.Key).Union(right.Select(p => p.Key))
                .Where(key => !left.ContainsKey(key) || !right.ContainsKey(key) || !JsonNode.DeepEquals(left[key], right[key]))
                .ToArray();
            return changed.Length > 0 && changed.All(key => Allowed([.. path, key], left[key], right[key]));
        }
    }

    internal static string TransitionChoice(JsonNode? grant, string id) =>
        Names(grant?["transitions"]).Contains(id) ? "always" :
        grant?["conditionalTransitions"]?[id] is { } condition ? "when:" + condition : "";

    internal static void SetTransitionChoice(JsonObject grant, string id, string choice)
    {
        Toggle(grant, "transitions", id, choice == "always");
        if (choice.StartsWith("when:", StringComparison.Ordinal))
            Ensure(grant, "conditionalTransitions")[id] = choice[5..];
        else
            (grant["conditionalTransitions"] as JsonObject)?.Remove(id);
    }

    internal static void Strings(JsonNode parent, string key, IEnumerable<string> values)
    {
        var items = values.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal).ToArray();
        if (items.Length == 0) parent.AsObject().Remove(key);
        else parent[key] = new JsonArray(items.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());
    }

    internal static void Reference(JsonNode parent, string key, string id)
    {
        if (id.Length == 0) parent.AsObject().Remove(key);
        else parent[key] = id;
    }

    internal static void Destinations(JsonNode parent, string key, string text)
    {
        if (text == string.Join(", ", Names(parent[key]))) return;
        Strings(parent, key, text.Split(',', StringSplitOptions.TrimEntries));
    }

    internal static void Optional(JsonNode parent, string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) parent.AsObject().Remove(key);
        else parent[key] = value.Trim();
    }

    internal static void Toggle(JsonNode parent, string key, string item, bool include)
    {
        var existing = Names(parent[key]);
        Strings(parent, key, include ? existing.Append(item) : existing.Where(s => s != item));
    }

    internal static string Comparison(JsonNode? fields, JsonNode rule)
    {
        var field = Text(rule, "field");
        var date = Text(fields?[field], "type") == "date";
        var relation = Text(rule, "operator") switch
        {
            "greaterThan" => date ? "after" : "greater than",
            "greaterThanOrEqual" => date ? "on or after" : "at least",
            "lessThan" => date ? "before" : "less than",
            "lessThanOrEqual" => date ? "on or before" : "at most",
            var unknown => unknown
        };
        return $"{Label(fields, field)} {relation} {Label(fields, Text(rule, "otherField"))} when both are set";
    }
}
