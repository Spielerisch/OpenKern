using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenKern.Client.Components.Shared;

internal static partial class QuantityInput
{
    // Keep every significant digit for FieldValues and ViewComparisons. An incomplete
    // token is undefined, never the JSON null used for an explicit clear.
    internal static JsonElement Parse(string text)
    {
        text = text.Trim();
        if (!Number().IsMatch(text)) return default;

        // JSON requires a single leading zero for inputs such as .5 and 00.5.
        var unsigned = text.AsSpan(text[0] is '-' or '+' ? 1 : 0).TrimStart('0');
        var prefix = text[0] == '-' ? "-" : "";
        if (unsigned.IsEmpty || !char.IsAsciiDigit(unsigned[0])) prefix += "0";
        return JsonElement.Parse(string.Concat(prefix, unsigned));
    }

    [GeneratedRegex(@"\A[+-]?(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?\z")]
    private static partial Regex Number();
}
