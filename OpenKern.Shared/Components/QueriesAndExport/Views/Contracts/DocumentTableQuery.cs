using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.QueriesAndExport.Views.Contracts;

public sealed record DocumentTableQuery(string TypeId)
{
    // Null selects the available columns. An empty selection keeps just the record identity.
    public string[]? Columns { get; init; }
    public IReadOnlyDictionary<string, string>? Card { get; init; }
    public ViewSort? Sort { get; init; }
    public ViewFilter? Filter { get; init; }
}
