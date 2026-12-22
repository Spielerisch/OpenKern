using System.Text.Json;
using OpenKern.Components.DocumentsAndRelationships.RelationshipRules.Contracts;

namespace OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;

internal sealed partial record DocumentAuthority
{
    public bool TryProjectValue(string typeId, string field, JsonElement raw, out JsonElement visible,
        bool historical = false)
    {
        visible = raw;
        if (!CanSeeField(typeId, field, historical, out var target)) return false;
        if (target is null) return true;
        var restrictedIds = Definition.DocumentTypes[typeId].Fields.GetValueOrDefault(field)?.ShowRestrictedIds
                            ?? Retired?.GetValueOrDefault((typeId, field))?.ShowRestrictedIds ?? false;
        if (raw.ValueKind == JsonValueKind.String)
            return raw.TryGetGuid(out var id) && (CanReadDocument(target, id) || restrictedIds);
        if (raw.ValueKind != JsonValueKind.Array) return false;
        if (restrictedIds) return true;
        var allowed = ReferenceIds.Read(raw).Where(id => CanReadDocument(target, id)).ToArray();
        if (allowed.Length == 0 && raw.GetArrayLength() > 0) return false;
        if (allowed.Length != raw.GetArrayLength()) visible = JsonSerializer.SerializeToElement(allowed);
        return true;
    }

    public Dictionary<string, JsonElement> ProjectFields(string typeId, JsonElement raw, bool historical = false)
    {
        var fields = new Dictionary<string, JsonElement>();
        foreach (var field in raw.EnumerateObject())
            if (TryProjectValue(typeId, field.Name, field.Value, out var visible, historical))
                fields[field.Name] = visible;
        return fields;
    }

    public Guid[]? RestrictedReferenceIds(string typeId, string field, JsonElement? shown)
    {
        if (VisibleReferenceTargetType(typeId, field) is not { } target) return null;
        var ids = ReferenceIds.Read(shown).Where(id => !CanReadDocument(target, id)).ToArray();
        return ids.Length == 0 ? null : ids;
    }

    public IReadOnlyDictionary<string, Guid[]>? RestrictedReferences(string typeId, JsonElement shown)
    {
        var result = new Dictionary<string, Guid[]>();
        foreach (var field in shown.EnumerateObject())
            if (RestrictedReferenceIds(typeId, field.Name, field.Value) is { } ids)
                result.Add(field.Name, ids);
        return result.Count == 0 ? null : result;
    }
}