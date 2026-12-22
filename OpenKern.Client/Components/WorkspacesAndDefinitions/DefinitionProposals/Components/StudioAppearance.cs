using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BlazorBlueprint.Icons.Lucide.Data;

namespace OpenKern.Client.Components.WorkspacesAndDefinitions.DefinitionProposals.Components;

public sealed class StudioAppearance
{
    public string Icon { get; set; } = "";
    public string Color { get; set; } = "";

    public bool Valid => Color.Length == 0 ||
                         (Color.Length == 7 && Color[0] == '#' && Color.Skip(1).All(char.IsAsciiHexDigit));

    public static StudioAppearance Read(JsonObject definition, params string[] path)
    {
        var node = definition["appearance"];
        foreach (var key in path) node = node?[key];
        return new StudioAppearance { Icon = SetupJson.Text(node, "icon"), Color = SetupJson.Text(node, "color") };
    }

    public void Write(JsonObject definition, params string[] path)
    {
        if (!Valid) throw new InvalidOperationException("Enter # followed by six hexadecimal digits.");
        var node = SetupJson.Ensure(definition, "appearance");
        foreach (var key in path) node = SetupJson.Ensure(node, key);
        SetupJson.Optional(node, "icon", Icon);
        SetupJson.Optional(node, "color", Color);
        while (node.Count == 0 && node.Parent is JsonObject parent && node != definition)
        {
            parent.Remove(node.GetPropertyName());
            node = parent;
        }
    }
}

internal static class StudioIcons
{
    private static readonly Dictionary<string, string> Aliases = ReadAliases();

    private static readonly string[] First =
    [
        "circle", "diamond", "flag", "star", "check", "square", "triangle", "bookmark", "bug", "package", "users",
        "folder"
    ];

    internal static readonly string[] All = First
        .Concat(LucideIconData.GetAvailableIcons().Except(Aliases.Keys).Except(First).Order(StringComparer.Ordinal))
        .ToArray();

    private static readonly ILookup<string, string> Alternatives =
        Aliases.ToLookup(pair => pair.Value, pair => pair.Key);

    private static Dictionary<string, string> ReadAliases()
    {
        using var stream = typeof(StudioIcons).Assembly.GetManifestResourceStream("lucide-aliases.json")!;
        using var doc = JsonDocument.Parse(stream);
        return doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
    }

    internal static string[] Search(string input)
    {
        var words = Regex.Split(input.Trim().ToLowerInvariant(), @"[\s_-]+").Where(w => w.Length > 0).ToArray();
        if (words.Length == 0) return All;
        var phrase = string.Join('-', words);

        int Rank(string name)
        {
            return name == phrase ? 0 :
                name.StartsWith(phrase, StringComparison.Ordinal) ? 1 :
                words.All(name.Contains) ? 2 : 3;
        }

        return All.Select(id => (id, rank: Alternatives[id].Append(id).Min(Rank))).Where(p => p.rank < 3)
            .OrderBy(p => p.rank).ThenBy(p => p.id, StringComparer.Ordinal).Select(p => p.id).ToArray();
    }
}