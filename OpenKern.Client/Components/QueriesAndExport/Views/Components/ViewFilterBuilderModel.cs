using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using BlazorBlueprint.Primitives;
using BlazorBlueprint.Primitives.Filtering;
using OpenKern.Client.Components.Shared;
using OpenKern.Client.Components.WorkspacesAndDefinitions.DefinitionProposals.Components;
using OpenKern.Client.Components.QueriesAndExport.Views.DataAccess;
using OpenKern.Client.Configuration;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Business;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Client.Components.QueriesAndExport.Views.Components;

internal sealed class ViewFilterBuilderModel
{
    internal FilterDefinition Filter { get; set; }
    internal List<FilterField> Fields { get; } = [];
    private readonly Dictionary<string, string> _kinds = [];
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    internal ViewFilterBuilderModel(JsonObject fields, JsonObject states, ViewFilter? source)
    {
        if (states.Count > 0) Fields.Add(new FilterField { Name = "state", Label = UiText.Get("Workflow state"),
            Type = FilterFieldType.Enum, Options = states.Select(s => new SelectOption<string>(s.Key, s.Value!.ToString())).ToArray() });
        foreach (var (id, field) in fields.Where(p => (bool?)p.Value?["multiple"] != true))
        {
            var kind = _kinds[id] = SetupJson.Text(field, "type");
            var label = SetupJson.Text(field, "label");
            Fields.Add(new FilterField { Name = "field:" + id, Label = label, Type = kind switch
            {
                "quantity" => FilterFieldType.Number, "date" => FilterFieldType.Date, "boolean" => FilterFieldType.Boolean,
                _ => FilterFieldType.Text
            } });
            if (kind != "text") continue;
            Fields.Add(new FilterField { Name = "me:" + id, Label = UiText.Format("{0} is me", label), Type = FilterFieldType.Boolean });
            Fields.Add(new FilterField { Name = "length:" + id, Label = UiText.Format("Length of {0}", label), Type = FilterFieldType.Number });
        }
        Filter = source is null ? new() : ReadGroup(source);
    }

    private FilterDefinition ReadGroup(ViewFilter group) => new()
    {
        Operator = group.Match == "any" ? LogicalOperator.Or : LogicalOperator.And,
        Conditions = group.Conditions.Select(Read).ToList(),
        Groups = (group.Groups ?? []).Select(ReadGroup).ToList()
    };

    private FilterCondition Read(ViewCondition term)
    {
        var field = term.Field;
        var kind = field is null ? "state" : _kinds.GetValueOrDefault(field);
        var length = term.Measure == "length" || term.Operator == "lengthGreaterThan";
        var condition = new FilterCondition { Field = field is null ? "state" :
            (term.Actor is not null ? "me:" : length ? "length:" : "field:") + field };
        if (term.Actor is not null || kind == "boolean")
        {
            var valueIsTrue = term.Actor is not null || term.Value.ValueKind == JsonValueKind.True;
            var matchTrue = term.Operator == "equals" ? valueIsTrue : !valueIsTrue;
            condition.Operator = matchTrue ? FilterOperator.IsTrue : FilterOperator.IsFalse;
            return condition;
        }
        condition.Operator = term.Operator == "lengthGreaterThan" ? FilterOperator.GreaterThan :
            Enum.Parse<FilterOperator>(term.Operator, ignoreCase: true);
        var value = term.Value;
        if (value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return condition;
        if (condition.Operator is FilterOperator.In or FilterOperator.NotIn)
            condition.Value = value.EnumerateArray().Select(v => v.GetString()!).ToArray();
        else if (condition.Operator is FilterOperator.InLast or FilterOperator.InNext)
        {
            condition.Value = value[0].GetInt32();
            condition.ValueEnd = Enum.Parse<InLastPeriod>(value[1].GetString()!);
        }
        else if (condition.Operator is FilterOperator.DateIs or FilterOperator.DateIsNot)
            condition.Value = Enum.Parse<DatePreset>(value.GetString()!);
        else if (condition.Operator == FilterOperator.Between)
        {
            condition.Value = Scalar(value[0]);
            condition.ValueEnd = Scalar(value[1]);
        }
        else condition.Value = Scalar(value);
        return condition;

        object? Scalar(JsonElement operand)
        {
            if (operand.ValueKind == JsonValueKind.Number) return operand.GetRawText();
            if (kind == "date") return DateTime.ParseExact(operand.GetString()!, "yyyy-MM-dd", Invariant);
            return operand.GetString();
        }
    }

    internal bool TryBuild(out ViewFilter? filter, out string? error)
    {
        return TryBuildGroup(Filter, out filter, out error);
    }

    private bool TryBuildGroup(FilterDefinition group, out ViewFilter? filter, out string? error)
    {
        filter = null;
        error = null;
        var terms = new List<ViewCondition>();
        foreach (var condition in group.Conditions)
        {
            var field = Fields.FirstOrDefault(f => f.Name == condition.Field);
            if (field is null)
            {
                error = UiText.Get("Choose an available field for each condition.");
                return false;
            }
            var system = field.Name == "state";
            var id = system ? null : field.Name[(field.Name.IndexOf(':') + 1)..];
            var kind = system ? "state" : _kinds[id!];
            var subject = field.Name.StartsWith("me:", StringComparison.Ordinal);
            var length = field.Name.StartsWith("length:", StringComparison.Ordinal);
            var op = JsonNamingPolicy.CamelCase.ConvertName(condition.Operator.ToString());
            var value = Operand(condition, length ? "quantity" : kind);
            if (condition.Operator is FilterOperator.IsTrue or FilterOperator.IsFalse)
                op = subject && condition.Operator == FilterOperator.IsFalse ? "notEquals" : "equals";
            var legacyLength = length && op == "greaterThan" && value is not null &&
                int.TryParse(value.ToString(), NumberStyles.None, Invariant, out _);
            var term = new ViewCondition(id, system ? "state" : null, legacyLength ? "lengthGreaterThan" : op,
                subject || value is null ? default : JsonSerializer.SerializeToElement(value, DirectoryJson.Default.JsonNode))
                { Actor = subject ? "subject" : null, Measure = length && !legacyLength ? "length" : null };
            if (!ViewComparisons.Valid(kind, term))
            {
                error = UiText.Format("Enter a valid value for {0}.", field.Label);
                return false;
            }
            terms.Add(term);
        }
        var groups = new List<ViewFilter>();
        foreach (var child in group.Groups)
        {
            if (!TryBuildGroup(child, out var nested, out error)) return false;
            if (nested is null)
            {
                error = UiText.Get("Add a condition to the empty group or remove it.");
                return false;
            }
            groups.Add(nested);
        }
        if (terms.Count + groups.Count > 0)
            filter = new ViewFilter(group.Operator == LogicalOperator.And ? "all" : "any", terms)
                { Groups = groups.Count > 0 ? groups : null };
        return true;
    }

    private static JsonNode? Operand(FilterCondition condition, string kind)
    {
        var value = condition.Value;
        switch (condition.Operator)
        {
            case FilterOperator.IsEmpty or FilterOperator.IsNotEmpty: return null;
            case FilterOperator.IsTrue or FilterOperator.IsFalse: return condition.Operator == FilterOperator.IsTrue;
            case FilterOperator.In or FilterOperator.NotIn:
                return value is IEnumerable<string> values ? new JsonArray(values.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()) : null;
            case FilterOperator.InLast or FilterOperator.InNext:
                return int.TryParse(Convert.ToString(value, Invariant), out var n)
                    ? new JsonArray(n, condition.ValueEnd?.ToString() ?? nameof(InLastPeriod.Days)) : null;
            case FilterOperator.DateIs or FilterOperator.DateIsNot: return value?.ToString();
            case FilterOperator.Between: return new JsonArray(Scalar(value), Scalar(condition.ValueEnd));
            default: return Scalar(value);
        }

        JsonNode? Scalar(object? input)
        {
            if (input is null) return null;
            if (kind == "date" && input is DateTime date) return date.ToString("yyyy-MM-dd", Invariant);
            var text = Convert.ToString(input, Invariant);
            if (kind != "quantity") return JsonValue.Create(text);
            var token = QuantityInput.Parse(text ?? "");
            return token.ValueKind == JsonValueKind.Number ? JsonValue.Create(token) : null;
        }
    }
}
