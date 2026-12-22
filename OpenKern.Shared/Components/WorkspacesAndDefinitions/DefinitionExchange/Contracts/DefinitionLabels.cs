namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

public sealed class DefinitionLabels
{
    private readonly WorkspaceDefinition _definition;
    private readonly WorkspaceLabels[] _layers;

    public DefinitionLabels(WorkspaceDefinition definition, string? language)
    {
        _definition = definition;
        var catalogs = definition.Translations.ToDictionary(StringComparer.OrdinalIgnoreCase);
        var preferences = new[] { language, definition.DefaultLanguage }.OfType<string>()
            .SelectMany(LanguageTag.Fallbacks).Distinct(StringComparer.OrdinalIgnoreCase);
        // Overlay the least preferred catalog first so each individual label can fall back independently.
        _layers = preferences.Where(catalogs.ContainsKey).Select(tag => catalogs[tag]).Reverse().ToArray();
    }

    public string WorkspaceLabel => _layers.LastOrDefault(layer => layer.Label is not null)?.Label ?? _definition.Label;

    public string ViewLabel(string id)
    {
        return _layers.LastOrDefault(layer => layer.Views.ContainsKey(id))?.Views[id] ?? _definition.Views[id].Label;
    }

    public DocumentTypeLabels TypeLabels(string id)
    {
        var type = _definition.DocumentTypes[id];
        var overrides = _layers.Select(layer => layer.DocumentTypes.GetValueOrDefault(id)).OfType<DocumentTypeLabels>()
            .ToArray();
        return new DocumentTypeLabels
        {
            Label = overrides.LastOrDefault(layer => layer.Label is not null)?.Label ?? type.Label,
            Fields = Overlay(type.Fields.ToDictionary(p => p.Key, p => p.Value.Label), overrides.Select(l => l.Fields)),
            States = Overlay(type.Workflow?.States.ToDictionary() ?? [], overrides.Select(l => l.States)),
            Transitions = Overlay(type.Workflow?.Transitions.ToDictionary(p => p.Key, p => p.Value.Label) ?? [],
                overrides.Select(l => l.Transitions))
        };
    }

    public static WorkspaceLabels Resolve(WorkspaceDefinition definition, string? language)
    {
        var lookup = new DefinitionLabels(definition, language);
        return new WorkspaceLabels
        {
            Label = lookup.WorkspaceLabel,
            Views = definition.Views.Keys.ToDictionary(id => id, lookup.ViewLabel),
            Roles =
                Overlay(definition.Roles.Keys.ToDictionary(id => id, id => id), lookup._layers.Select(l => l.Roles)),
            DocumentTypes = definition.DocumentTypes.Keys.ToDictionary(id => id, lookup.TypeLabels)
        };
    }

    private static Dictionary<string, string> Overlay(Dictionary<string, string> labels,
        IEnumerable<IReadOnlyDictionary<string, string>> layers)
    {
        foreach (var layer in layers)
        foreach (var (id, translation) in layer)
            labels[id] = translation;
        return labels;
    }
}