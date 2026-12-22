using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentValidation.Contracts;
using OpenKern.Components.DocumentsAndRelationships.RelationshipRules.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.CrossCutting.ErrorHandling;

namespace OpenKern.Components.DocumentsAndRelationships.DocumentValidation.Business;

internal sealed class DocumentValues : IDocumentValues
{
    public void AuthorizePatch(DocumentAuthority actor, string typeId, JsonElement patch, bool creating = false)
    {
        AuthorizeOwningFields(actor, typeId, patch);
        var fields = actor.Definition.DocumentTypes[typeId].Fields;
        // Even null or a round-tripped projection replaces the entire stored set.
        foreach (var field in patch.EnumerateObject())
            if ((!creating && !actor.CanReplaceSet(fields[field.Name])) ||
                (field.Value.ValueKind != JsonValueKind.Null && !actor.CanReadValue(typeId, field.Name, field.Value)))
                throw new WorkspaceProblemException(403, "forbidden",
                    "The caller cannot set one or more supplied fields.");
    }

    public void AuthorizeOwningFields(DocumentAuthority actor, string typeId, JsonElement patch)
    {
        if (patch.ValueKind != JsonValueKind.Object)
            throw new WorkspaceProblemException(422, "invalid_fields", "Supply field values as a JSON object.");
        foreach (var property in patch.EnumerateObject())
        {
            string name;
            try
            {
                name = property.Name;
            }
            catch (InvalidOperationException)
            {
                throw new WorkspaceProblemException(400, "invalid_request", "Invalid Unicode in a field name.");
            }

            var allowed = actor.CanSeeField(typeId, name) && actor.CanEditField(typeId, name);
            if (!allowed)
                throw new WorkspaceProblemException(403, "forbidden",
                    "The caller cannot set one or more supplied fields.");
        }
    }

    public JsonElement Merge(DocumentAuthority actor, string typeId, DocumentTypeDefinition type, JsonElement previous,
        JsonElement patch, IReadOnlyList<string> requiredForTransition, DocumentAuthority? currentReader)
    {
        var values = previous.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
        foreach (var (name, value) in patch.EnumerateObject().Select(p => (p.Name, p.Value)))
            if (value.ValueKind == JsonValueKind.Null)
            {
                values.Remove(name);
            }
            else
            {
                var field = type.Fields[name];
                if (!FieldValues.TryNormalize(name, field, value, out var next, out var error))
                    throw new WorkspaceProblemException(422, "invalid_field", error);
                if (field.TargetType is { } target)
                {
                    previous.TryGetProperty(name, out var prior);
                    if (ReferenceIds.Read(next).Except(ReferenceIds.Read(prior))
                        .Any(id => !actor.CanReadDocument(target, id)))
                        throw new WorkspaceProblemException(403, "forbidden",
                            "Adding a relationship requires permission to read its target.");
                    if (field.Multiple && next.GetArrayLength() == 0)
                    {
                        values.Remove(name);
                        continue;
                    }
                }

                values[name] = next;
            }

        foreach (var (name, field) in type.Fields)
        {
            if (!field.Required && !requiredForTransition.Contains(name, StringComparer.Ordinal)) continue;
            if (values.TryGetValue(name, out var value) && FieldValues.HasRequiredValue(field, value)) continue;
            if (CanExplain(name))
                throw new WorkspaceProblemException(422, "required_field", $"Field '{name}' is required.");
            throw new WorkspaceProblemException(422, "validation_failed", "Document validation failed.");
        }

        var proposed = JsonSerializer.SerializeToElement(values);
        foreach (var failure in FieldComparisons.Failed(type, proposed))
        {
            if (CanExplain(failure.Field) && CanExplain(failure.OtherField))
                throw new WorkspaceProblemException(422, "field_comparison", FieldComparisons.Explain(failure));
            throw new WorkspaceProblemException(422, "validation_failed", "Document validation failed.");
        }

        return proposed;

        bool CanExplain(string field)
        {
            return actor.CanReadField(typeId, field) && currentReader?.CanReadField(typeId, field) != false;
        }
    }

    public void ValidateConditionalRequirements(DocumentAuthority actor, string typeId, TransitionDefinition transition,
        JsonElement proposed)
    {
        var type = actor.Definition.DocumentTypes[typeId];
        foreach (var (field, id) in transition.RequiredFieldsWhen)
        {
            var condition = type.Conditions[id];
            if (!condition.Matches(proposed, actor.Actor.Subject) ||
                (proposed.TryGetProperty(field, out var value) &&
                 FieldValues.HasRequiredValue(type.Fields[field], value))) continue;
            if (actor.CanReadField(typeId, condition.Field) && actor.CanReadField(typeId, field))
                throw new WorkspaceProblemException(422, "required_field", $"Field '{field}' is required.");
            throw new WorkspaceProblemException(422, "validation_failed", "Document validation failed.");
        }
    }
}