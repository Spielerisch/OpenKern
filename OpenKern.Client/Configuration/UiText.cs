using System.Globalization;
using System.Resources;

namespace OpenKern.Client.Configuration;

internal static class UiText
{
    private static readonly ResourceManager Resources =
        new("OpenKern.Client.Configuration.Interface", typeof(UiText).Assembly) { IgnoreCase = true };

    internal static string Get(string english)
    {
        var culture = CultureInfo.CurrentUICulture;
        var text = Resources.GetString(english, culture) ?? english;
        // English uses both "Record" as a heading and "record" in counts.
        // Preserve the caller's casing only for untranslated English labels.
        if (text != english && text.Equals(english, StringComparison.OrdinalIgnoreCase) &&
            Resources.GetResourceSet(culture, true, true) == Resources.GetResourceSet(CultureInfo.InvariantCulture, true, true))
            return english;
        return text;
    }

    internal static string Format(string english, params object[] values)
    {
        return string.Format(CultureInfo.CurrentCulture, Get(english), values);
    }
}
