using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.Serialization;

namespace OpenKern.Components.DocumentsAndRelationships.DocumentValidation.Contracts;

public static class FieldValues
{
    public static bool HasRequiredValue(FieldDefinition field, JsonElement value)
    {
        return value.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) &&
               (!field.Multiple || (value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0)) &&
               (field.Type != "text" || (value.ValueKind == JsonValueKind.String &&
                                         !string.IsNullOrWhiteSpace(StringValue(value))));
    }

    public static bool TryNormalize(string name, FieldDefinition field, JsonElement value, out JsonElement result,
        [NotNullWhen(false)] out string? error)
    {
        result = value;
        error = null;
        switch (field.Type)
        {
            case "boolean" when value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                return true;
            case "quantity" when value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var quantity):
                // Preserve numeric equality across wire formats, including for unique keys.
                using (var normalized = JsonDocument.Parse(quantity.ToString("G29", CultureInfo.InvariantCulture)))
                {
                    if (JsonElement.DeepEquals(value, normalized.RootElement))
                    {
                        result = normalized.RootElement.Clone();
                        return true;
                    }
                }

                break;
            case "date" when value.ValueKind == JsonValueKind.String &&
                             DateOnly.TryParseExact(StringValue(value), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                                 DateTimeStyles.None, out var date):
                result = JsonSerializer.SerializeToElement(date, ScalarJson.Default.DateOnly);
                return true;
            case "reference" when field.Multiple && value.ValueKind == JsonValueKind.Array:
                var ids = new SortedSet<Guid>();
                foreach (var item in value.EnumerateArray())
                    if (item.ValueKind != JsonValueKind.String || !Guid.TryParse(StringValue(item), out var target) ||
                        !ids.Add(target))
                    {
                        error = $"Field '{name}' requires distinct document IDs.";
                        return false;
                    }

                result = JsonSerializer.SerializeToElement(ids.ToArray(), ScalarJson.Default.GuidArray);
                return true;
            case "reference" when !field.Multiple && value.ValueKind == JsonValueKind.String &&
                                  Guid.TryParse(StringValue(value), out var id):
                result = JsonSerializer.SerializeToElement(id, ScalarJson.Default.Guid);
                return true;
            case "text" when value.ValueKind == JsonValueKind.String:
                var text = StringValue(value);
                if (text is not null && !text.Contains('\0'))
                {
                    result = JsonSerializer.SerializeToElement(text, ScalarJson.Default.String);
                    return true;
                }

                break;
        }

        error = $"Field '{name}' requires a valid {field.Type} value.";
        return false;
    }

    private static string? StringValue(JsonElement value)
    {
        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            return null;
        } // Invalid Unicode escape.
    }
}