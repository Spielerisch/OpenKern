using System.Text.Json;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.DocumentValidation.Contracts;

public static class FieldComparisons
{
    public static IEnumerable<FieldComparisonRule> Failed(DocumentTypeDefinition type, JsonElement fields)
    {
        if (fields.ValueKind != JsonValueKind.Object) yield break;
        foreach (var rule in type.FieldRules)
        {
            if (!fields.TryGetProperty(rule.Field, out var left) ||
                !fields.TryGetProperty(rule.OtherField, out var right))
                continue;
            // A draft can have incomplete operands. Scalar validation owns their format errors.
            if (!type.Fields.TryGetValue(rule.Field, out var field)) continue;
            int order;
            if (field.Type == "date")
            {
                if (left.ValueKind != JsonValueKind.String || right.ValueKind != JsonValueKind.String) continue;
                order = string.CompareOrdinal(left.GetString(), right.GetString());
            }
            else
            {
                if (left.ValueKind != JsonValueKind.Number || right.ValueKind != JsonValueKind.Number ||
                    !left.TryGetDecimal(out var first) || !right.TryGetDecimal(out var second)) continue;
                order = first.CompareTo(second);
            }

            var valid = rule.Operator switch
            {
                "greaterThan" => order > 0, "greaterThanOrEqual" => order >= 0,
                "lessThan" => order < 0, "lessThanOrEqual" => order <= 0,
                _ => false
            };
            if (!valid) yield return rule;
        }
    }

    public static string Explain(FieldComparisonRule rule)
    {
        return $"Fields '{rule.Field}' and '{rule.OtherField}' must satisfy '{rule.Operator}'.";
    }
}