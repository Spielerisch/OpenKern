using System.Globalization;
using System.Text.Json;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.Serialization;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Business;

public static class ViewComparisons
{
    private static readonly string[] Presets = ["Today", "Yesterday", "Tomorrow", "ThisWeek", "LastWeek",
        "NextWeek", "ThisMonth", "LastMonth", "NextMonth", "ThisQuarter", "LastQuarter", "ThisYear", "LastYear"];

    public static bool Valid(string kind, ViewCondition term)
    {
        if (term.Actor is not null)
            return kind == "text" && term.Actor == "subject" && term.Measure is null &&
                   term.Operator is "equals" or "notEquals" && term.Value.ValueKind == JsonValueKind.Undefined;
        if (term.Measure is not null)
        {
            if (term.Measure != "length" || kind != "text") return false;
            kind = "quantity";
        }

        var value = term.Value;
        switch (term.Operator)
        {
            case "isEmpty" or "isNotEmpty": return kind != "boolean" && value.ValueKind == JsonValueKind.Undefined;
            case "contains" or "notContains" or "startsWith" or "endsWith":
                return kind is "text" or "reference" && IsText(value);
            case "in" or "notIn":
                return kind == "state" && value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0 &&
                       value.EnumerateArray().All(IsText);
            case "dateIs" or "dateIsNot":
                return kind == "date" && IsText(value) && Presets.Contains(value.GetString());
            case "inLast" or "inNext":
                return kind == "date" && Pair(value) && value[0].ValueKind == JsonValueKind.Number &&
                       value[0].TryGetInt32(out var count) && count >= 0 && IsText(value[1]) &&
                       value[1].GetString() is "Days" or "Weeks" or "Months" or "Hours" or "Minutes" or "Seconds";
            case "between":
                return kind is "quantity" or "date" && Pair(value) && Scalar(kind, value[0]) && Scalar(kind, value[1]);
            case "lessThan" or "greaterThan" or "lessOrEqual" or "greaterOrEqual":
                return kind is "quantity" or "date" && Scalar(kind, value);
            case "equals" or "notEquals": return Scalar(kind, value);
            case "lengthGreaterThan":
                return kind == "text" && value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var length) &&
                       length is >= 0 and <= int.MaxValue && length == decimal.Truncate(length) &&
                       JsonElement.DeepEquals(value, JsonSerializer.SerializeToElement((int)length, ScalarJson.Default.Int32));
            default: return false;
        }
    }

    private static bool Pair(JsonElement value) => value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 2;

    private static bool IsText(JsonElement value) => value.ValueKind == JsonValueKind.String &&
                                                     PortableDefinitionJson.Validate(value).Count == 0;

    private static bool Scalar(string kind, JsonElement value) => kind switch
    {
        "text" or "state" => IsText(value),
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "quantity" => value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number) &&
                      JsonElement.DeepEquals(value, JsonSerializer.SerializeToElement(number, ScalarJson.Default.Decimal)),
        "date" => IsText(value) && DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
        "reference" => IsText(value) && Guid.TryParse(value.GetString(), out _),
        _ => false
    };

    public static IEnumerable<string> StateIds(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => [value.GetString()!],
        JsonValueKind.Array => value.EnumerateArray().Select(v => v.GetString()!),
        _ => []
    };
}
