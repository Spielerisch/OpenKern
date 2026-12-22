using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OpenKern.Components.WorkspacesAndDefinitions.Themes.Contracts;

namespace OpenKern.Client.Components.WorkspacesAndDefinitions.Themes.DataAccess;

internal static partial class ThemeImport
{
    internal static ThemePalette Read(string source)
    {
        if (source.Length > 65536) throw new FormatException("Theme imports are limited to 64 KB.");
        var palette = new ThemePalette();
        if (source.TrimStart().StartsWith('{'))
        {
            var json = JsonNode.Parse(source, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject ?? throw new FormatException("Expected a theme object.");
            var vars = json["cssVars"] as JsonObject ?? json;
            ReadMap(vars["theme"], palette.Light);
            ReadMap(vars["theme"], palette.Dark);
            ReadMap(vars["light"], palette.Light);
            ReadMap(vars["dark"], palette.Dark);
        }
        else
        {
            var css = Comments().Replace(source, "");
            foreach (Match block in ModeBlocks().Matches(css))
            {
                var tokens = block.Groups[1].Value == ":root" ? palette.Light : palette.Dark;
                foreach (var declaration in block.Groups[2].Value.Split(';'))
                {
                    var pair = declaration.Split(':', 2, StringSplitOptions.TrimEntries);
                    if (pair is [var name, var value] && name.StartsWith("--")) Add(tokens, name[2..], value);
                }
            }
        }
        if (palette.Light.Count + palette.Dark.Count == 0)
            throw new FormatException("No supported theme tokens found.");
        // tweakcn commonly declares mode-independent fonts and radius only on :root.
        foreach (var name in ThemeTokens.Dimensions)
            if (palette.Light.TryGetValue(name, out var value)) palette.Dark.TryAdd(name, value);
        return palette;
    }

    private static void ReadMap(JsonNode? node, Dictionary<string, string> tokens)
    {
        if (node is null) return;
        if (node is not JsonObject map) throw new FormatException("Expected an object containing theme tokens.");
        foreach (var (name, value) in map)
        {
            if (value is JsonValue item && item.TryGetValue<string>(out var text)) Add(tokens, name, text);
            else if (ThemeTokens.Known(name)) throw new FormatException($"Invalid value for --{name}.");
        }
    }

    private static void Add(Dictionary<string, string> tokens, string name, string value)
    {
        if (name == "sidebar-background") name = "sidebar"; // Tailwind v3
        if (!ThemeTokens.Known(name)) return;
        value = value.Trim();
        if (LegacyHsl().IsMatch(value)) value = $"hsl({value})";
        if (!ThemeTokens.Valid(name, value)) throw new FormatException($"Unsupported value for --{name}.");
        tokens[name] = value;
    }

    [GeneratedRegex(@"/\*[\s\S]*?\*/")]
    private static partial Regex Comments();
    [GeneratedRegex(@"(?:\A|[}\s])(:root|\.dark)\s*\{([^{}]*)\}")]
    private static partial Regex ModeBlocks();
    [GeneratedRegex(@"\A[+-]?[\d.]+\s+[\d.]+%\s+[\d.]+%(?:\s*/\s*[\d.]+%?)?\z")]
    private static partial Regex LegacyHsl();
}
