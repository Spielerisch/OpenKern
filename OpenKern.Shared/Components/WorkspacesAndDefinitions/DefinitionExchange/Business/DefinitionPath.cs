using System.Globalization;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Business;

// JSON Pointer locations in draft diagnostics use the same escaping as schema errors.
internal readonly record struct DefinitionPath(string Pointer)
{
    public static DefinitionPath Create(params object[] segments)
    {
        return new DefinitionPath("").Combine(segments);
    }

    public DefinitionPath Combine(params object[] segments)
    {
        var escaped = segments.Select(segment => Convert.ToString(segment, CultureInfo.InvariantCulture)!
            .Replace("~", "~0").Replace("/", "~1"));
        return new DefinitionPath(Pointer + "/" + string.Join("/", escaped));
    }

    public override string ToString()
    {
        return Pointer;
    }
}