using System.Text.Json;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

public interface IDefinitionValidator
{
    DefinitionValidationResult Validate(JsonElement input);
}

public sealed record DefinitionValidationResult(ValidatedDefinition? Definition, IReadOnlyList<DefinitionIssue> Issues);

public sealed class ValidatedDefinition
{
    internal ValidatedDefinition(WorkspaceDefinition model, JsonElement original)
    {
        Model = model;
        Original = original.Clone();
    }

    public WorkspaceDefinition Model { get; }
    public JsonElement Original { get; }
}