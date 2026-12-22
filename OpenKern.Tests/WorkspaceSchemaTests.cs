using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using Xunit;

namespace OpenKern.Tests;

public sealed class WorkspaceSchemaTests
{
    private static readonly JsonSchema Schema = JsonSchema.FromFile(
        Path.Combine(AppContext.BaseDirectory, "schemas", "workspace-definition.schema.json"));

    [Theory]
    [InlineData("issue-tracker.json")]
    [InlineData("inventory.json")]
    [InlineData("workshop-reservations.json")]
    public void ExampleConformsToPublishedSchema(string fileName)
    {
        using var example = JsonDocument.Parse(ReadExample(fileName));
        var result = Schema.Evaluate(example.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });

        Assert.True(result.IsValid, JsonSerializer.Serialize(result));
    }

    [Fact]
    public void MissingWorkspaceLabelProducesRequiredPropertyError()
    {
        var example = JsonNode.Parse(ReadExample("issue-tracker.json"))!.AsObject();
        Assert.True(example.Remove("label"));

        var result = Schema.Evaluate(JsonSerializer.SerializeToElement(example),
            new EvaluationOptions { OutputFormat = OutputFormat.Hierarchical });

        Assert.False(result.IsValid);
        Assert.Contains("label", result.Errors!["required"]);
    }

    private static string ReadExample(string fileName)
    {
        return File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "examples", fileName));
    }
}
