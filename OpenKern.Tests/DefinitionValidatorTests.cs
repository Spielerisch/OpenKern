using System.Text.Json;
using System.Text.Json.Nodes;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Business;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed class DefinitionValidatorTests
{
    private static readonly string SchemaPath =
        Path.Combine(AppContext.BaseDirectory, "schemas", "workspace-definition.schema.json");

    private static readonly IDefinitionValidator Validator = new DefinitionValidator(SchemaPath);

    [Fact]
    public void HistoricalStatesAreValidOnlyInArchiveAndReadPolicies()
    {
        var definition = ReadExample("issue-tracker");
        var issue = definition["documentTypes"]!["issue"]!;
        issue["historicalStates"] = new JsonArray("former");
        issue["actionStates"] = JsonNode.Parse("""
            {"restore":["former"],"redactArchived":["former"],"deleteArchived":["former"],
             "read":["former","todo"],"readHistory":["former"]}
            """);
        issue["fields"]!["title"]!["readStates"] = new JsonArray("former");
        definition["roles"]!["reviewer"]!["documents"] =
            JsonNode.Parse("""{"issue":{"readWhen":[{"states":["former"]}]}}""");
        Assert.Empty(Validate(definition).Issues);

        issue["historicalStates"] = new JsonArray("former", "todo");
        issue["actionStates"]!["restore"] = new JsonArray("unknown");
        issue["actionStates"]!["archive"] = new JsonArray("former");
        issue["fields"]!["title"]!["editStates"] = new JsonArray("former");
        issue["workflow"]!["initialState"] = "former";
        var errors = Validate(definition).Issues;
        Assert.Contains(errors, e => e.Code == "active_historical_state");
        Assert.Equal(4, errors.Count(e => e.Code == "unknown_reference"));
    }

    [Fact]
    public void BoardConfigurationValidatesCardSlotsDisplayFieldsAndLaneIds()
    {
        var definition = ReadExample("issue-tracker");
        var type = definition["documentTypes"]!["issue"]!;
        type["displayField"] = "project";
        type["workflow"]!["stateOrder"] = new JsonArray("todo", "missing");
        definition["views"]!["myOpenIssues"]!["card"] = JsonNode.Parse("""{"flagged":"title","group":"absent"}""");
        var errors = Validate(definition).Issues;
        Assert.Contains(errors, e => e.Code == "invalid_display_field");
        Assert.Contains(errors, e => e.Code == "invalid_card_field");
        Assert.Equal(2, errors.Count(e => e.Code == "unknown_reference"));
    }

    [Theory]
    [InlineData("""{"label":"Flag","field":"title","operator":"equals","value":true}""")]
    [InlineData("""{"label":"Flag","field":"flagged","operator":"equals","actor":"subject"}""")]
    [InlineData("""{"label":"Flag","field":"flagged","operator":"equals","value":true,"actor":"subject"}""")]
    [InlineData("""{"label":"Flag","field":"flagged","operator":"equals"}""")]
    [InlineData("""{"label":"Flag","field":"project","operator":"notEquals","value":"other"}""")]
    [InlineData("""{"label":"Flag","field":"missing","operator":"equals","value":"other"}""")]
    public void ReusableConditionRequiresOneTypedOperand(string condition)
    {
        var definition = ReadExample("issue-tracker");
        var issue = definition["documentTypes"]!["issue"]!;
        issue["fields"]!["flagged"] = JsonNode.Parse("""{"label":"Flag","type":"boolean"}""");
        issue["conditions"]!["test"] = JsonNode.Parse(condition);
        Assert.Null(Validate(definition).Definition);
    }

    [Fact]
    public void ReusableConditionBindingsValidateEveryReferenceWithinItsType()
    {
        var definition = ReadExample("issue-tracker");
        var project = definition["documentTypes"]!["project"]!;
        project["fields"]!["name"]!["editWhen"] = "assigned";
        var issue = definition["documentTypes"]!["issue"]!;
        issue["fields"]!["resolution"]!["editWhen"] = "absent";
        var close = issue["workflow"]!["transitions"]!["close"]!;
        close["runWhen"] = "absent";
        close["requiredFieldsWhen"] = JsonNode.Parse("""{"absent":"assigned","resolution":"absent"}""");
        var grant = definition["roles"]!["assignee"]!["documents"]!["issue"]!;
        grant["readWhen"] = JsonNode.Parse("""[{"condition":"absent"}]""");
        grant["conditionalTransitions"] = JsonNode.Parse("""{"absent":"assigned","close":"absent"}""");
        var errors = Validate(definition).Issues;
        Assert.Equal(8, errors.Count);
        Assert.All(errors, error => Assert.Equal("unknown_reference", error.Code));
    }

    [Theory]
    [InlineData("""{"workspace":{"color":"red"}}""")]
    [InlineData("""{"workspace":{"icon":"<svg/>"}}""")]
    [InlineData("""{"badges":{"flagged":{}}}""")]
    [InlineData("""{"states":{"issue":{"unknown":{"color":"#112233"}}}}""")]
    [InlineData("""{"documentTypes":{"unknown":{"icon":"circle"}}}""")]
    [InlineData("""{"records":{"unknown":{"icon":"circle"}}}""")]
    public void AppearanceRequiresKnownStylesAndValidTargets(string appearance)
    {
        var definition = ReadExample("issue-tracker");
        definition["appearance"] = JsonNode.Parse(appearance);
        Assert.Null(Validate(definition).Definition);
    }

    [Theory]
    [InlineData("issue-tracker", "issue", "Issue")]
    [InlineData("inventory", "stock", "Stock")]
    public void ValidExampleProducesTypedDefinition(string example, string typeId, string label)
    {
        var result = Validate(ReadExample(example));

        Assert.Empty(result.Issues);
        Assert.Equal(label, Assert.IsType<ValidatedDefinition>(result.Definition).Model.DocumentTypes[typeId].Label);
    }

    [Theory]
    [InlineData("reference", "block", true)]
    [InlineData("reference", "preserve", true)]
    [InlineData("reference", "detach", false)]
    [InlineData("text", "preserve", false)]
    public void TargetDeletionPolicyRequiresAReferenceAndAKnownPolicy(string type, string policy, bool valid)
    {
        var input = ReadExample("inventory");
        var field = input["documentTypes"]!["stock"]!["fields"]!["warehouse"]!.AsObject();
        field["type"] = type;
        field["onTargetDelete"] = policy;
        if (type != "reference") field.Remove("targetType");
        var result = Validate(input);
        Assert.Equal(valid, result.Definition is not null);
        if (valid)
            Assert.Equal(policy, result.Definition!.Model.DocumentTypes["stock"].Fields["warehouse"].OnTargetDelete);
    }

    [Fact]
    public void WholeSecondTransitionTimeoutAcceptsJsonExponentNotation()
    {
        var definition = ReadExample("issue-tracker");
        definition["documentTypes"]!["issue"]!["workflow"]!["transitions"]!["close"]!["timeoutSeconds"] =
            JsonNode.Parse("1e1");

        var result = Validate(definition);

        Assert.Empty(result.Issues);
        var type = Assert.IsType<ValidatedDefinition>(result.Definition).Model.DocumentTypes["issue"];
        Assert.Equal(10d, type.Workflow!.Transitions["close"].TimeoutSeconds);
    }

    [Fact]
    public void IndependentValidatorCanLoadSameSchemaAndKeepTheOriginalAfterRequestDisposal()
    {
        var anotherHostValidator = new DefinitionValidator(SchemaPath);
        var json = ReadExample("issue-tracker").ToJsonString();
        DefinitionValidationResult result;
        using (var request = JsonDocument.Parse(json))
        {
            result = anotherHostValidator.Validate(request.RootElement);
        }

        var definition = Assert.IsType<ValidatedDefinition>(result.Definition);
        using var expected = JsonDocument.Parse(json);
        Assert.True(JsonElement.DeepEquals(expected.RootElement, definition.Original));
    }

    [Theory]
    [InlineData("issue-tracker", "/documentTypes/issue/workflow/initialState")]
    [InlineData("issue-tracker", "/documentTypes/issue/workflow/transitions/close/from")]
    [InlineData("issue-tracker", "/documentTypes/issue/workflow/transitions/close/to")]
    [InlineData("issue-tracker", "/documentTypes/issue/workflow/transitions/close/requiredFields/0")]
    [InlineData("issue-tracker", "/documentTypes/issue/fields/project/eligibleStates/0")]
    [InlineData("issue-tracker", "/documentTypes/issue/fields/resolution/readRoles/0")]
    [InlineData("issue-tracker", "/claimMappings/0/role")]
    [InlineData("issue-tracker", "/views/openIssues/typeId")]
    [InlineData("issue-tracker", "/views/openIssues/sort/field")]
    [InlineData("issue-tracker", "/views/openIssues/columns/0")]
    [InlineData("issue-tracker", "/views/openIssues/filter/conditions/0/value")]
    [InlineData("issue-tracker", "/roles/closer/documents/issue/transitions/0")]
    [InlineData("inventory", "/documentTypes/stock/fields/warehouse/targetType")]
    [InlineData("inventory", "/documentTypes/stock/unique/0/1")]
    public void ReportsUnknownReferenceAtItsUse(string example, string path)
    {
        var definition = ReadExample(example);
        var value = definition;
        foreach (var part in path.Split('/').Skip(1))
            value = value is JsonArray array ? array[int.Parse(part)]! : value[part]!;
        value.ReplaceWith("missing");

        var result = Validate(definition);

        Assert.Null(result.Definition);
        var issue = Assert.Single(result.Issues);
        Assert.Equal("unknown_reference", issue.Code);
        Assert.Equal(path, issue.Path);
        Assert.Contains("missing", issue.Message);
    }

    [Fact]
    public void ChecksMissingDocumentGrantTargetAndTransitionOnWorkflowFreeType()
    {
        var definition = ReadExample("inventory");
        var documents = definition["roles"]!["counter"]!["documents"]!.AsObject();
        documents["old/bin~A"] = new JsonObject();
        documents["stock"]!["transitions"] = new JsonArray("approve");

        var result = Validate(definition);

        Assert.Null(result.Definition);
        Assert.Equal(2, result.Issues.Count);
        Assert.Contains(result.Issues, i => i == new DefinitionIssue("unknown_reference",
            "/roles/counter/documents/old~1bin~0A", "Unknown document type 'old/bin~A'."));
        Assert.Contains(result.Issues, i => i == new DefinitionIssue("unknown_reference",
            "/roles/counter/documents/stock/transitions/0", "Unknown transaction 'approve'."));
    }

    [Theory]
    [InlineData("""{"field":"missing","operator":"equals","value":"x"}""", "unknown_reference")]
    [InlineData("""{"field":"quantity","operator":"equals","value":"10"}""", "invalid_condition")]
    [InlineData("""{"field":"quantity","operator":"lengthGreaterThan","value":3}""", "invalid_condition")]
    [InlineData("""{"system":"state","operator":"equals","value":"draft"}""", "unknown_reference")]
    [InlineData("""{"field":"quantity","system":"state","operator":"equals","value":3}""", "schema_violation")]
    public void SavedViewRejectsInvalidComparisons(string condition, string code)
    {
        var input = ReadExample("inventory");
        input["views"]!["stockOnHand"]!["filter"] = new JsonObject
        {
            ["match"] = "any", ["conditions"] = new JsonArray(JsonNode.Parse(condition))
        };
        var result = Validate(input);
        Assert.Null(result.Definition);
        Assert.Contains(result.Issues,
            i => i.Code == code && i.Path.StartsWith("/views/stockOnHand/filter/conditions/0"));
    }

    [Fact]
    public void StructuralFailureReturnsInputPathBeforeResolvingReferences()
    {
        var definition = ReadExample("inventory");
        definition["documentTypes"]!["stock"]!["fields"]!["quantity"]!["type"] = "unsupported";
        definition["claimMappings"]![0]!["role"] = "missing";

        var result = Validate(definition);

        Assert.Null(result.Definition);
        Assert.NotEmpty(result.Issues);
        Assert.All(result.Issues, i => Assert.Equal("schema_violation", i.Code));
        Assert.Contains(result.Issues, i => i.Path == "/documentTypes/stock/fields/quantity/type");
    }

    [Fact]
    public void UnknownPropertyProducesAnIssueAtTheAdditionalProperty()
    {
        var definition = ReadExample("issue-tracker");
        definition["unexpected"] = "value";

        var result = Validate(definition);

        Assert.Null(result.Definition);
        Assert.Contains(result.Issues, i => i.Code == "schema_violation" && i.Path == "/unexpected");
    }

    [Theory]
    [InlineData("""{"roles":{"ops":{},"ops":{}}}""", "duplicate_property", "/roles/ops")]
    [InlineData("""{"label":"L\u0000abel"}""", "invalid_text", "/label")]
    [InlineData("""{"label":"\ud800"}""", "invalid_text", "/label")]
    public void RejectsInputThatCannotRoundTripThroughJsonb(string json, string code, string path)
    {
        using var document = JsonDocument.Parse(json);

        var result = Validator.Validate(document.RootElement);

        Assert.Null(result.Definition);
        var issue = Assert.Single(result.Issues);
        Assert.Equal(code, issue.Code);
        Assert.Equal(path, issue.Path);
    }

    private static JsonNode ReadExample(string example)
    {
        return JsonNode.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "examples", $"{example}.json")))!;
    }

    [Theory]
    [InlineData("""{"de":{"documentTypes":{"issue":{"states":{"no/~state":"Status"}}}}}""", "unknown_reference",
        "/translations/de/documentTypes/issue/states/no~1~0state")]
    [InlineData("""{"de":{"documentTypes":{"project":{"transitions":{"start":"Starten"}}}}}""", "unknown_reference",
        "/translations/de/documentTypes/project/transitions/start")]
    [InlineData("""{"de":{"roles":{"other":"Andere"}}}""", "unknown_reference", "/translations/de/roles/other")]
    [InlineData("""{"de":{"views":{"missing":"Ansicht"}}}""", "unknown_reference", "/translations/de/views/missing")]
    [InlineData("""{"de":{},"DE":{}}""", "duplicate_language", "/translations/DE")]
    [InlineData("""{"de-u":{}}""", "invalid_language", "/translations/de-u")]
    [InlineData("""{"de":{"label":"  "}}""", "schema_violation", "/translations/de/label")]
    public void RejectsInvalidTranslationEntries(string translations, string code, string path)
    {
        var definition = ReadExample("issue-tracker");
        definition["translations"] = JsonNode.Parse(translations);
        var result = Validate(definition);
        Assert.Null(result.Definition);
        Assert.Contains(result.Issues, issue => issue.Code == code && issue.Path == path);
    }

    [Fact]
    public void TranslationLookupFallsBackThroughDefaultLanguageAndPreservesOpaqueIds()
    {
        var definition = ReadExample("issue-tracker");
        definition["defaultLanguage"] = "fr-CA";
        definition["documentTypes"]!["issue"]!["fields"]!["amount/~net"] =
            JsonNode.Parse("""{"label":"Amount","type":"quantity"}""");
        definition["translations"]!["fr"] =
            JsonNode.Parse("""{"label":"Assistance","documentTypes":{"issue":{"fields":{"amount/~net":"Montant"}}}}""");
        var model = Assert.IsType<ValidatedDefinition>(Validate(definition).Definition).Model;
        var labels = DefinitionLabels.Resolve(model, "de-Latn-CH-u-co-phonebk");
        Assert.Equal("Vorgangsverwaltung", labels.Label);
        Assert.Equal("Montant", labels.DocumentTypes["issue"].Fields["amount/~net"]);
        Assert.Equal("Title", labels.DocumentTypes["issue"].Fields["title"]);
        Assert.Equal("Assistance", DefinitionLabels.Resolve(model, null).Label);
    }

    private static DefinitionValidationResult Validate(JsonNode definition)
    {
        return Validator.Validate(JsonSerializer.SerializeToElement(definition));
    }
}
