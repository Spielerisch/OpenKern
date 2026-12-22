using System.Text.RegularExpressions;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

public static partial class LanguageTag
{
    // RFC 5646 also admits a fixed set of grandfathered tags outside the normal grammar.
    private static readonly HashSet<string> Grandfathered = new(StringComparer.OrdinalIgnoreCase)
    {
        "en-GB-oed", "i-ami", "i-bnn", "i-default", "i-enochian", "i-hak", "i-klingon", "i-lux", "i-mingo",
        "i-navajo", "i-pwn", "i-tao", "i-tay", "i-tsu", "sgn-BE-FR", "sgn-BE-NL", "sgn-CH-DE"
    };

    [GeneratedRegex(@"\A(?:(?:[a-z]{2,3}(?:-[a-z]{3}){0,3}|[a-z]{4,8})(?:-[a-z]{4})?(?:-(?:[a-z]{2}|[0-9]{3}))?" +
                    @"(?:-(?<variant>[a-z0-9]{5,8}|[0-9][a-z0-9]{3}))*(?:-(?<extension>[a-wy-z0-9])(?:-[a-z0-9]{2,8})+)*" +
                    @"(?:-x(?:-[a-z0-9]{1,8})+)?|x(?:-[a-z0-9]{1,8})+)\z")]
    private static partial Regex Syntax();

    public static bool IsValid(string tag)
    {
        if (!tag.All(char.IsAscii)) return false;
        if (Grandfathered.Contains(tag)) return true;
        var match = Syntax().Match(tag.ToLowerInvariant());
        return match.Success && Unique(match.Groups["variant"]) && Unique(match.Groups["extension"]);
    }

    private static bool Unique(Group group)
    {
        return group.Captures.Select(capture => capture.Value).Distinct(StringComparer.Ordinal).Count() ==
               group.Captures.Count;
    }

    public static IEnumerable<string> Fallbacks(string tag)
    {
        while (true)
        {
            yield return tag;
            var cut = tag.LastIndexOf('-');
            if (cut < 0) yield break;
            // Remove a trailing extension singleton together with its final subtag (RFC 4647 lookup).
            while (cut >= 2 && tag[cut - 2] == '-') cut -= 2;
            if (cut == 1) yield break;
            tag = tag[..cut];
        }
    }
}