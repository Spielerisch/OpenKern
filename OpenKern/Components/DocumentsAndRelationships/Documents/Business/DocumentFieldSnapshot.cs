using System.Text.Json;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.Business;

internal static class DocumentFieldSnapshot
{
    // Retirement preserves the stored record. New revisions, archives, and staged
    // transitions capture only the fields that belong to the active type.
    public static JsonElement ActiveFields(DocumentTypeDefinition type, JsonElement stored)
    {
        if (stored.EnumerateObject().All(p => type.Fields.ContainsKey(p.Name))) return stored;
        return JsonSerializer.SerializeToElement(stored.EnumerateObject().Where(p => type.Fields.ContainsKey(p.Name))
            .ToDictionary(p => p.Name, p => p.Value));
    }

    public static JsonElement RestoreFields(DocumentTypeDefinition type, JsonElement archived, JsonElement stored)
    {
        // Only the current record may carry a retained value into a restore.
        var active = ActiveFields(type, archived);
        var retired = stored.EnumerateObject().Where(p => !type.Fields.ContainsKey(p.Name)).ToArray();
        if (retired.Length == 0) return active;
        var restored = active.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
        foreach (var property in retired) restored[property.Name] = property.Value;
        return JsonSerializer.SerializeToElement(restored);
    }
}