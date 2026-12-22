using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OpenKern.Components.WorkspacesAndDefinitions.Themes.Contracts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ThemePalette
{
    [AllowNull]
    public Dictionary<string, string> Light { get; init => field = value ?? []; } = [];
    [AllowNull]
    public Dictionary<string, string> Dark { get; init => field = value ?? []; } = [];

    public ThemePalette Copy() => new() { Light = new(Light), Dark = new(Dark) };

    public IEnumerable<(string Mode, string Token)> InvalidTokens()
    {
        foreach (var (mode, tokens) in new[] { ("light", Light), ("dark", Dark) })
        foreach (var (key, value) in tokens)
            if (!ThemeTokens.Valid(key, value)) yield return (mode, key);
    }
}

public sealed record PublishedTheme(int Revision, ThemePalette Palette);

public static partial class ThemeTokens
{
    public static readonly string[] Colors = """
        primary primary-foreground background foreground secondary secondary-foreground
        accent accent-foreground muted muted-foreground card card-foreground popover popover-foreground
        destructive destructive-foreground border input ring chart-1 chart-2 chart-3 chart-4 chart-5
        sidebar sidebar-foreground sidebar-primary sidebar-primary-foreground sidebar-accent sidebar-accent-foreground sidebar-border sidebar-ring
        link-color selection selection-foreground selection-line check-bg check-ink check-line shadow-color backdrop
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    public static readonly string[] Dimensions = ["radius", "font-sans", "font-serif", "font-mono"];
    public static bool Known(string key) => Colors.Contains(key) || Dimensions.Contains(key);

    // Literal token values only. Imported styles never introduce selectors, external resources or CSS rules.
    private const string Number = @"[+-]?(?:\d+(?:\.\d+)?|\.\d+)";
    private const string Channel = Number + "%?";
    private const string Hue = Number + "(?:deg|rad|grad|turn)?";
    private const string Alpha = @"(?:\s*/\s*" + Channel + ")?";
    [GeneratedRegex(@"\A(?:\#(?:[\da-f]{3,4}|[\da-f]{6}|[\da-f]{8})|oklch\(\s*" + Channel + @"\s+" + Channel + @"\s+" + Hue + Alpha + @"\s*\)|hsla?\(\s*" + Hue + @"\s+" + Number + @"%\s+" + Number + "%" + Alpha + @"\s*\)|rgba?\(\s*" + Channel + @"\s+" + Channel + @"\s+" + Channel + Alpha + @"\s*\)|hsla?\(\s*" + Hue + @"\s*,\s*" + Number + @"%\s*,\s*" + Number + @"%(?:\s*,\s*" + Channel + @")?\s*\)|rgba?\(\s*" + Channel + @"\s*,\s*" + Channel + @"\s*,\s*" + Channel + @"(?:\s*,\s*" + Channel + @")?\s*\))\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ColorLiteral();
    [GeneratedRegex(@"\A(?:0|(?:\d+(?:\.\d+)?|\.\d+)(?:px|rem|em))\z")]
    private static partial Regex Radius();
    private const string Font = """(?:[a-zA-Z][a-zA-Z0-9 -]*|'[a-zA-Z0-9 -]+'|"[a-zA-Z0-9 -]+")""";
    [GeneratedRegex(@"\A" + Font + @"(?:\s*,\s*" + Font + @")*\z")]
    private static partial Regex FontList();

    public static bool Valid(string key, string? value) => value is { Length: > 0 and <= 256 } && key switch
    {
        "radius" => Radius().IsMatch(value),
        "font-sans" or "font-serif" or "font-mono" => FontList().IsMatch(value),
        _ => Colors.Contains(key) && ColorLiteral().IsMatch(value)
    };
}
