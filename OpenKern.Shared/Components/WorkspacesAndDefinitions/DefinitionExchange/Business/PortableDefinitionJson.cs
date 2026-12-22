using System.Text.Json;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Business;

public static class PortableDefinitionJson
{
    public static IReadOnlyList<DefinitionIssue> Validate(JsonElement input)
    {
        var issues = new List<DefinitionIssue>();
        CheckPortableJson(input, new DefinitionPath(""), issues);
        return issues;
    }

    // jsonb discards duplicate keys and cannot represent NUL or unpaired UTF-16 surrogates.
    // Reject these before the schema evaluator or storage can interpret a different definition.
    private static void CheckPortableJson(JsonElement value, DefinitionPath path, List<DefinitionIssue> issues)
    {
        try
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Object:
                    var names = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var property in value.EnumerateObject())
                    {
                        var name = property.Name;
                        var memberPath = path.Combine(name);
                        CheckText(name, memberPath, issues);
                        if (!names.Add(name))
                            issues.Add(new DefinitionIssue("duplicate_property", memberPath.ToString(),
                                "Duplicate property name."));
                        CheckPortableJson(property.Value, memberPath, issues);
                    }

                    break;
                case JsonValueKind.Array:
                    var index = 0;
                    foreach (var item in value.EnumerateArray())
                        CheckPortableJson(item, path.Combine(index++), issues);
                    break;
                case JsonValueKind.String:
                    CheckText(value.GetString()!, path, issues);
                    break;
            }
        }
        catch (InvalidOperationException)
        {
            issues.Add(new DefinitionIssue("invalid_text", path.ToString(), "Invalid Unicode text."));
        }
    }

    private static void CheckText(string text, DefinitionPath path, List<DefinitionIssue> issues)
    {
        if (text.Contains('\0'))
            issues.Add(new DefinitionIssue("invalid_text", path.ToString(), "Text contains a NUL character."));
    }
}