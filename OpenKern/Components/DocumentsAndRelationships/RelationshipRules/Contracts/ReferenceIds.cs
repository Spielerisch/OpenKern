using System.Text.Json;

namespace OpenKern.Components.DocumentsAndRelationships.RelationshipRules.Contracts;

internal static class ReferenceIds
{
    public static IEnumerable<Guid> Read(JsonElement? value)
    {
        if (value is { ValueKind: JsonValueKind.String } single && single.TryGetGuid(out var id))
            yield return id;
        else if (value is { ValueKind: JsonValueKind.Array } multiple)
            foreach (var element in multiple.EnumerateArray())
                if (element.ValueKind == JsonValueKind.String && element.TryGetGuid(out var item))
                    yield return item;
    }
}