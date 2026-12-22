using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.Business;

internal sealed class SubjectDirectory(IConfiguration settings) : ISubjectDirectory
{
    public ReadableField Describe(Guid workspace, string type, ReadableField field, JsonElement values, bool editable)
    {
        if (field.Type != "text") return field;
        var entries = settings.GetSection($"SubjectDirectories:{workspace}:{type}:{field.FieldId}").GetChildren();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in entries)
            if (entry["Subject"] is { Length: > 0 } subject && entry["Name"] is { Length: > 0 } name)
                names[subject] = name;
        if (names.Count == 0) return field;
        var current = values.TryGetProperty(field.FieldId, out var value) && value.ValueKind == JsonValueKind.String
            ? names.GetValueOrDefault(value.GetString()!)
            : null;
        return field with { SubjectLabel = current, SubjectChoices = editable ? names : null };
    }
}
