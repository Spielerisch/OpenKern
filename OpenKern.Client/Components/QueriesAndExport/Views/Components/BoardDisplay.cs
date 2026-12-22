using System.Globalization;
using System.Text.Json;
using OpenKern.Client.Configuration;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.QueriesAndExport.Views.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Client.Components.QueriesAndExport.Views.Components;

internal static class BoardDisplay
{
    private static readonly string[] LaneTones = ["var(--chart-1)", "var(--chart-2)", "var(--chart-3)", "var(--chart-4)"];
    private static readonly string[] LaneIcons = ["◌", "◐", "◎", "⊙"];

    public static (string Color, string Symbol) Lane(ElementAppearance? appearance, int index)
    {
        return (Color(appearance) ?? LaneTones[index % LaneTones.Length],
            Symbol(appearance, LaneIcons[index % LaneIcons.Length]));
    }

    public static bool CanMoveTo(DocumentView row, string target)
    {
        return row.State != target && row.Capabilities is { Pending: false } capabilities &&
               capabilities.Transitions.Values.Any(action => action.TargetState == target);
    }

    public static string Initials(string label)
    {
        return string.Concat(label.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Take(2).Select(word => StringInfo.GetNextTextElement(word).ToUpperInvariant()));
    }

    public static string? Color(ElementAppearance? appearance)
    {
        return appearance?.Color is { Length: 7 } color && color[0] == '#' && color.Skip(1).All(char.IsAsciiHexDigit)
            ? color
            : null;
    }

    public static string Symbol(ElementAppearance? appearance, string fallback)
    {
        return appearance?.Icon switch
        {
            "circle" => "●", "diamond" => "◆", "flag" => "⚑", "star" => "★", "check" => "✓", "square" => "▪",
            "triangle" => "▲", _ => fallback
        };
    }

    public static string? CardValue(DocumentView row, ViewPresentation view, string slot)
    {
        if (!view.Card.TryGetValue(slot, out var field) ||
            row.CardFields?.TryGetValue(field.FieldId, out var value) != true) return null;
        return FieldValue(value, field, view, row);
    }

    public static string? FieldValue(JsonElement value, ReadableField field, ViewPresentation view, DocumentView row)
    {
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        if (field.TargetType is null)
            return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
        if (value.ValueKind == JsonValueKind.Array)
            return string.Join(", ", value.EnumerateArray().Select(Reference).OfType<string>());
        return Reference(value);

        string? Reference(JsonElement item)
        {
            if (item.ValueKind != JsonValueKind.String || !item.TryGetGuid(out var id)) return null;
            if (row.DeletedReferenceIds?.GetValueOrDefault(field.FieldId)?.Contains(id) == true)
                return UiText.Get("Deleted");
            if (row.RestrictedReferences?.GetValueOrDefault(field.FieldId)?.Contains(id) == true)
                return UiText.Get("Restricted");
            return view.ReferenceLabels.GetValueOrDefault(id);
        }
    }

    public static string FilterGroup(ViewFilterGroup group, ViewPresentation view)
    {
        var clauses = group.Conditions.Select(c => Filter(c, view)).Concat(group.Groups.Select(g => FilterGroup(g, view)));
        return "(" + string.Join(" " + UiText.Get(group.Match == "all" ? "and" : "or") + " ", clauses) + ")";
    }

    public static string Filter(ViewFilterTerm term, ViewPresentation view)
    {
        var op = term.Operator switch
        {
            "equals" => "=", "notEquals" => "≠", "lengthGreaterThan" => "length >",
            "greaterThan" => ">", "greaterOrEqual" => "≥", "lessThan" => "<", "lessOrEqual" => "≤",
            "notContains" => UiText.Get("does not contain"), "startsWith" => UiText.Get("starts with"),
            "endsWith" => UiText.Get("ends with"), "notIn" => UiText.Get("not in"),
            "dateIs" => UiText.Get("is"), "dateIsNot" => UiText.Get("is not"),
            "inNext" => UiText.Get("in the next"),
            "isEmpty" => UiText.Get("is empty"), "isNotEmpty" => UiText.Get("is not empty"), _ => UiText.Get(term.Operator)
        };
        var label = term.System == "state" ? UiText.Get("State") : term.Label;
        if (term.Measure == "length") label = UiText.Format("Length of {0}", label);
        if (term.Actor == "subject") return $"{label} {op} {UiText.Get("me")}";
        if (term.Value is not { } value) return term.Operator is "isEmpty" or "isNotEmpty" ? $"{label} {op}" : label;
        if (value.ValueKind == JsonValueKind.Array)
        {
            if (term.Operator == "inLast")
            {
                var count = value[0].GetInt32();
                var unit = value[1].GetString()!.ToLowerInvariant();
                return UiText.Format("{0} today (UTC) and the previous {1} {2}", label, count,
                    UiText.Get(count == 1 ? unit.TrimEnd('s') : unit));
            }
            var values = value.EnumerateArray().Select(v => term.System == "state"
                ? view.Lanes.FirstOrDefault(l => l.StateId == v.GetString())?.Label ?? v.ToString() : v.ToString());
            return $"{label} {op} {string.Join(", ", values)}";
        }
        var operand = value.ToString();
        if (term.System == "state") operand = view.Lanes.FirstOrDefault(l => l.StateId == operand)?.Label ?? operand;
        if (value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var id))
            operand = view.ReferenceLabels.GetValueOrDefault(id) ?? operand;
        return $"{label} {op} {operand}";
    }
}
