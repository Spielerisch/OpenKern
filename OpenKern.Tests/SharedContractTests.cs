using System.Text.Json;
using System.Text.Json.Nodes;
using OpenKern.Client.Components.WorkspacesAndDefinitions.DefinitionProposals.DataAccess;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentValidation.Contracts;
using OpenKern.Components.QueriesAndExport.Views.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Business;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed class SharedContractTests
{
    [Fact]
    public void DirectoryWireTypesAndDraftRulesUseOnlyTheSharedAssemblyAndBaseLibraries()
    {
        var shared = typeof(WorkspaceCatalog).Assembly;
        Assert.Equal("OpenKern.Shared", shared.GetName().Name);
        Assert.Same(shared, typeof(ViewPage).Assembly);
        Assert.Same(shared, typeof(WorkspaceDefinition).Assembly);
        Assert.Same(shared, typeof(FieldValues).Assembly);
        Assert.Same(shared, typeof(DefinitionReferences).Assembly);
        Assert.All(shared.GetReferencedAssemblies(), reference =>
            Assert.StartsWith("System.", reference.Name, StringComparison.Ordinal));
    }

    [Fact]
    public void ClientCanSerializeAFieldlessCloseAndACurrentUserFilter()
    {
        var options = JsonSerializerOptions.Web;
        var close = JsonSerializer.SerializeToElement(new RunTransition(default, 3), options);
        Assert.False(close.TryGetProperty("fields", out _));
        Assert.Equal(3, close.GetProperty("expectedRevision").GetInt64());

        var condition = new ViewCondition("assignee", null, "equals", default) { Actor = "subject" };
        var filter = JsonSerializer.SerializeToElement(condition, options);
        Assert.False(filter.TryGetProperty("value", out _));
        Assert.Equal(condition, filter.Deserialize<ViewCondition>(options));
    }

    [Theory]
    [InlineData("issue-tracker")]
    [InlineData("inventory")]
    public void DraftEditorValidatesPortableDefinitionsWithOmittedOptionalCollections(string example)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "examples", example + ".json");
        var definition = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.Empty(DraftDefinition.Validate(definition));
    }

    [Fact]
    public void DraftCanCheckMissingInputsAndApplyTheSameNumericRuleAsASave()
    {
        var quantity = new FieldDefinition("Budget", "quantity");
        var type = new DocumentTypeDefinition("Issue", new Dictionary<string, FieldDefinition>
        {
            ["spent"] = quantity, ["budget"] = quantity
        }) { FieldRules = [new FieldComparisonRule("spent", "lessThanOrEqual", "budget")] };

        Assert.False(FieldValues.HasRequiredValue(quantity, default));
        Assert.False(FieldValues.TryNormalize("spent", quantity, JsonSerializer.SerializeToElement(""), out _,
            out var error));
        Assert.Equal("Field 'spent' requires a valid quantity value.", error);
        using var incomplete = JsonDocument.Parse("""{"budget":8,"spent":null}""");
        Assert.Empty(FieldComparisons.Failed(type, incomplete.RootElement));
        using var over = JsonDocument.Parse("""{"budget":8,"spent":9}""");
        Assert.Equal("spent", Assert.Single(FieldComparisons.Failed(type, over.RootElement)).Field);
    }

    [Fact]
    public void DraftReportsTheEscapedPathOfDuplicatePortableProperties()
    {
        using var draft = JsonDocument.Parse("""{"a/b~":[{"x":1,"x":2}]}""");
        var issue = Assert.Single(PortableDefinitionJson.Validate(draft.RootElement));
        Assert.Equal(("duplicate_property", "/a~1b~0/0/x"), (issue.Code, issue.Path));
    }
}