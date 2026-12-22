using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using BlazorBlueprint.Primitives.Filtering;
using OpenKern.Client.Components.QueriesAndExport.Views.Components;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed class FilterBuilderTests
{
    [Theory]
    [InlineData(".5", "0.5")]
    [InlineData("-000.50", "-0.50")]
    [InlineData("000e+2", "0")]
    [InlineData("0012.50", "12.50")]
    public void QuantityFilterPreservesDecimalInput(string text, string expected)
    {
        var fields = JsonNode.Parse("""{"qty":{"type":"quantity","label":"Quantity"}}""")!.AsObject();
        var model = new ViewFilterBuilderModel(fields, [], null);
        model.Filter.Conditions.Add(new FilterCondition { Field = "field:qty", Operator = FilterOperator.Equals, Value = text });
        Assert.True(model.TryBuild(out var filter, out var error), error);
        Assert.True(JsonElement.DeepEquals(JsonElement.Parse(expected), Assert.Single(filter!.Conditions).Value));
    }

    [Theory]
    [InlineData("1e-29")]
    [InlineData("12345678901234567890123456789.5")]
    [InlineData("1e-")]
    [InlineData("null")]
    public void QuantityFilterRejectsInvalidScalarsAndEitherBound(string invalid)
    {
        var fields = JsonNode.Parse("""{"qty":{"type":"quantity","label":"Quantity"}}""")!.AsObject();
        var model = new ViewFilterBuilderModel(fields, [], null);
        var condition = new FilterCondition { Field = "field:qty", Operator = FilterOperator.Equals, Value = invalid };
        model.Filter.Conditions.Add(condition);
        Assert.False(model.TryBuild(out _, out _));
        condition.Operator = FilterOperator.Between;
        condition.ValueEnd = "12.50";
        Assert.False(model.TryBuild(out _, out _));
        condition.Value = "0";
        condition.ValueEnd = invalid;
        Assert.False(model.TryBuild(out _, out var error));
        Assert.Contains("Quantity", error);

        condition.ValueEnd = "1e-28";
        Assert.True(model.TryBuild(out var filter, out error), error);
        Assert.True(JsonElement.DeepEquals(JsonElement.Parse("[0,1e-28]"), Assert.Single(filter!.Conditions).Value));
    }

    [Fact]
    public void BuilderRoundTripsPrecisionDatesCurrentSubjectAndNestedConditions()
    {
        var fields = JsonNode.Parse("""{"title":{"type":"text","label":"Title"},"qty":{"type":"quantity","label":"Quantity"},"due":{"type":"date","label":"Due"}}""")!.AsObject();
        var input = JsonSerializer.Deserialize<ViewFilter>("""
            {"match":"all","conditions":[{"field":"qty","operator":"between","value":[0.00000000000000000001,1234567890123456789.125]}],
             "groups":[{"match":"any","conditions":[{"field":"title","operator":"lengthGreaterThan","value":2},
              {"field":"title","operator":"equals","actor":"subject"},{"field":"due","operator":"dateIs","value":"LastWeek"},
              {"field":"due","operator":"inNext","value":[3,"Days"]}]}]}
            """, JsonSerializerOptions.Web)!;
        var model = new ViewFilterBuilderModel(fields, [], input);
        Assert.Equal(FilterOperator.Between, Assert.Single(model.Filter.Conditions).Operator);
        Assert.True(model.TryBuild(out var output, out var error), error);
        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(input), JsonSerializer.SerializeToElement(output)));
    }
}

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task BlueprintFiltersMatchInPostgresAndSurvivePublishing()
    {
        var definition = Example("issue-tracker");
        var fields = definition["documentTypes"]!["issue"]!["fields"]!.AsObject();
        fields["amount"] = JsonNode.Parse("""{"label":"Amount","type":"quantity"}""");
        fields["due"] = JsonNode.Parse("""{"label":"Due","type":"date"}""");
        var filter = JsonNode.Parse("""
            {"match":"all","conditions":[{"field":"title","operator":"contains","value":"_100%"},
              {"field":"amount","operator":"between","value":[10,20]},
              {"field":"due","operator":"between","value":["2025-01-01","2025-01-31"]}],
             "groups":[{"match":"any","conditions":[{"field":"resolution","operator":"isEmpty"},
               {"field":"assignee","actor":"subject","operator":"equals"}]}]}
            """)!;
        definition["views"]!["filtered"] = new JsonObject { ["typeId"] = "issue", ["label"] = "Filtered",
            ["sort"] = new JsonObject { ["field"] = "title", ["direction"] = "asc" }, ["filter"] = filter.DeepClone() };
        await using var host = fixture.OpenHost(false);
        var workspace = await Activate(host, definition);
        using var editor = host.As("owner", "issue-editors");
        var hit = await CreateDocument(editor, workspace, "issue",
            new { title = "A_100%", amount = 11.5m, due = "2025-01-15", resolution = "present", assignee = "owner" });
        await CreateDocument(editor, workspace, "issue", new { title = "A_100%", amount = 11, due = "2025-02-01" });
        await CreateDocument(editor, workspace, "issue", new { title = "A_100%", amount = 9, due = "2025-01-01" });
        await CreateDocument(editor, workspace, "issue", new { title = "Ax100Z", amount = 15, due = "2025-01-31" });
        await AssertViewPage(editor, ViewUrl(workspace, "filtered"), 1, hit);
        var path = $"/api/workspaces/{workspace}/views/query";
        async Task<JsonElement> Run(JsonNode criteria)
        {
            using var response = await editor.PostAsJsonAsync(path, new { typeId = "issue", filter = criteria });
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        var result = await Run(filter);
        Assert.Equal(hit, Assert.Single(result.GetProperty("items").EnumerateArray()).GetProperty("documentId").GetGuid());
        Assert.Equal(1, result.GetProperty("presentation").GetProperty("filterGroups").GetArrayLength());
        var states = await Run(JsonNode.Parse("""{"match":"all","conditions":[{"system":"state","operator":"in","value":["todo"]},{"field":"title","measure":"length","operator":"between","value":[4,8]}]}""")!);
        Assert.Equal(4, states.GetProperty("total").GetInt32());
        var dates = await Run(JsonNode.Parse("""{"match":"all","conditions":[{"field":"due","operator":"dateIsNot","value":"ThisWeek"}]}""")!);
        Assert.Equal(4, dates.GetProperty("total").GetInt32());
        using var assignee = host.As("owner", "issue-assignees");
        using var denied = await assignee.PostAsJsonAsync(path, new { typeId = "issue", filter });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, denied.StatusCode);
    }
}
