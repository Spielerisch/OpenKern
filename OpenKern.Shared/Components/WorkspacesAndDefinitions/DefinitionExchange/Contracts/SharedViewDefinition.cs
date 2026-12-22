using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

public sealed record SharedViewDefinition(string Label, string TypeId, ViewSort Sort)
{
    [AllowNull]
    public IReadOnlyDictionary<string, string> Card
    {
        get;
        init => field = value ?? field;
    } = new Dictionary<string, string>();

    public ViewFilter? Filter { get; init; }

    [AllowNull]
    public IReadOnlyList<string> Columns
    {
        get;
        init => field = value ?? field;
    } = [];
}

public sealed record ViewSort(string Field, string Direction);

public sealed record ViewFilter(string Match, IReadOnlyList<ViewCondition> Conditions)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ViewFilter>? Groups { get; init; }

    public IEnumerable<ViewCondition> AllConditions() =>
        Conditions.Concat((Groups ?? []).SelectMany(group => group.AllConditions()));

    public ViewFilter MapConditions(Func<ViewCondition, ViewCondition> map) => this with
    {
        Conditions = Conditions.Select(map).ToArray(),
        Groups = Groups?.Select(group => group.MapConditions(map)).ToArray()
    };
}

public sealed record ViewCondition(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Field,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? System,
    string Operator,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    JsonElement Value)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Measure { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Actor { get; init; }
}