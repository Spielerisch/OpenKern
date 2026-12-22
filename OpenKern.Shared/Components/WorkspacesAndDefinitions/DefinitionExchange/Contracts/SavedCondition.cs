using System.Text.Json;
using System.Text.Json.Serialization;
using OpenKern.Serialization;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

public sealed record SavedCondition(
    string Label,
    string Field,
    string Operator,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    JsonElement Value)
{
    public string? Actor { get; init; }

    public JsonElement Operand(string subject)
    {
        return Actor is null ? Value : JsonSerializer.SerializeToElement(subject, ScalarJson.Default.String);
    }

    public bool Matches(JsonElement fields, string subject)
    {
        if (fields.ValueKind != JsonValueKind.Object || !fields.TryGetProperty(Field, out var actual)
                                                     || actual.ValueKind == JsonValueKind.Null) return false;
        var operand = Operand(subject);
        if (operand.ValueKind == JsonValueKind.Undefined) return false;
        var equal = JsonElement.DeepEquals(actual, operand);
        return Operator switch { "equals" => equal, "notEquals" => !equal, _ => false };
    }
}