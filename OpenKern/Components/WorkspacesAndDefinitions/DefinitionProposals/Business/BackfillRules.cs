using System.Text.Json;
using OpenKern.Components.DocumentsAndRelationships.DocumentValidation.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;
using OpenKern.CrossCutting.ErrorHandling;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Business;

internal static class BackfillRules
{
    internal static FieldBackfill Normalize(WorkspaceDefinition live, WorkspaceDefinition candidate, FieldBackfill input)
    {
        if (!live.DocumentTypes.TryGetValue(input.TypeId, out var current) ||
            !candidate.DocumentTypes.TryGetValue(input.TypeId, out var type) ||
            !type.Fields.TryGetValue(input.FieldId, out var field) ||
            !FieldBackfill.CanTarget(current.Fields.GetValueOrDefault(input.FieldId), field))
            throw Invalid("Choose a new field or a field that becomes required in this proposal.");
        if (input.SourceFieldId is { } sourceId)
        {
            if (input.Value.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
                throw Invalid("Choose either a fixed value or a source field.");
            if (sourceId == input.FieldId || !current.Fields.TryGetValue(sourceId, out var source) ||
                !FieldBackfill.Compatible(source, field))
                throw Invalid("Choose a different live field of the same type with matching reference settings.");
            return input with { Value = default };
        }
        if (!FieldValues.TryNormalize(input.FieldId, field, input.Value, out var value, out var error) ||
            !FieldValues.HasRequiredValue(field, value))
            throw Invalid(error ?? "Supply a nonempty value for the required field.");
        return input with { Value = value };

        WorkspaceProblemException Invalid(string detail) => new(422, "invalid_backfill", detail)
            { Errors = new[] { new DefinitionIssue("invalid_backfill", "/value", detail) } };
    }
}
