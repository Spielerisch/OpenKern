using System.Text.Json;
using Json.Schema;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Business;

internal sealed class DefinitionValidator : IDefinitionValidator
{
    private static readonly JsonSerializerOptions JsonOptions = new()
        { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly JsonSchema _schema;

    public DefinitionValidator(IWebHostEnvironment environment)
        : this(Path.Combine(environment.WebRootPath, "schemas", "workspace-definition.schema.json"))
    {
    }

    internal DefinitionValidator(string schemaPath)
    {
        _schema = JsonSchema.FromFile(schemaPath, new BuildOptions { SchemaRegistry = new SchemaRegistry() });
    }

    public DefinitionValidationResult Validate(JsonElement input)
    {
        var portableIssues = PortableDefinitionJson.Validate(input);
        if (portableIssues.Count != 0) return new DefinitionValidationResult(null, portableIssues);

        var result = _schema.Evaluate(input, new EvaluationOptions { OutputFormat = OutputFormat.List });
        if (!result.IsValid)
        {
            var issues = new List<DefinitionIssue>();
            AddErrors(result, issues);
            return new DefinitionValidationResult(null, issues);
        }

        var model = input.Deserialize<WorkspaceDefinition>(JsonOptions)!;
        var referenceIssues = DefinitionReferences.Validate(model);
        var definition = referenceIssues.Count == 0 ? new ValidatedDefinition(model, input) : null;
        return new DefinitionValidationResult(definition, referenceIssues);
    }

    private static void AddErrors(EvaluationResults result, List<DefinitionIssue> issues)
    {
        if (result.IsValid) return;
        if (result.Errors is { } errors)
            foreach (var error in errors.Values)
                issues.Add(new DefinitionIssue("schema_violation", result.InstanceLocation.ToString(), error));
        if (result.Details is { } details)
            foreach (var detail in details)
                AddErrors(detail, issues);
    }
}