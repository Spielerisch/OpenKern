using System.Text.Json;
using System.Text.Json.Serialization;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FieldBackfill(string TypeId, string FieldId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] JsonElement Value)
{
    [JsonConstructor]
    public FieldBackfill(string typeId, string fieldId) : this(typeId, fieldId, default) { }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceFieldId { get; init; }

    public static bool CanTarget(FieldDefinition? current, FieldDefinition proposed) =>
        current is null || (!current.Required && proposed.Required);

    public static string[] EligibleLiveTargetStates(FieldDefinition field, IReadOnlyList<StateMapping> mappings)
    {
        if (field.EligibleStates.Count == 0) return [];
        var states = field.EligibleStates.ToHashSet(StringComparer.Ordinal);
        foreach (var mapping in mappings.Where(m => m.TypeId == field.TargetType))
        {
            if (field.EligibleStates.Contains(mapping.To)) states.Add(mapping.From);
            else states.Remove(mapping.From);
        }
        return states.ToArray();
    }

    public static bool Compatible(FieldDefinition source, FieldDefinition destination) =>
        source.Type == destination.Type && source.Multiple == destination.Multiple &&
        source.TargetType == destination.TargetType;
}
