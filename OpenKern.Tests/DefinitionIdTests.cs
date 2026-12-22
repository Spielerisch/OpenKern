using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task TransitionsWithReservedCharactersKeepIndependentGrantsAndAuditIds()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        const string first = "advance/✓";
        const string other = "advance%2F✓";
        var transitions = definition["documentTypes"]!["issue"]!["workflow"]!["transitions"]!;
        transitions[first] = transitions["start"]!.DeepClone();
        transitions[other] = transitions["start"]!.DeepClone();
        definition["roles"]!["editor"]!["documents"]!["issue"]!["transitions"]!.AsArray().Add(first);
        definition["roles"]!["closer"]!["documents"]!["issue"]!["transitions"]!.AsArray().Add(other);
        var workspace = await Activate(host, definition);
        using var editor = host.As("editor", "issue-editors");
        using var closer = host.As("closer", "issue-closers");
        foreach (var (id, denied, allowed) in new[] { (first, closer, editor), (other, editor, closer) })
        {
            var path = DocumentUrl(workspace, await CreateIssue(editor, workspace, "Advance"));
            var transition = QueryHelpers.AddQueryString(path + "/transitions", "transition", id);
            await Error(await denied.PostAsJsonAsync(transition, new { expectedRevision = 1 }),
                HttpStatusCode.Forbidden);
            await Write(allowed, HttpMethod.Post, transition, new { expectedRevision = 1 }, HttpStatusCode.OK);
            var history = await editor.GetFromJsonAsync<JsonElement>(path + "/history");
            Assert.Equal(2, history.GetArrayLength());
            Assert.Equal(id, String(history[1], "transactionId"));
        }
    }

    [Fact]
    public async Task RetiredFieldsWithReservedCharactersRemainSeparatelyManageable()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        const string type = "support/issue";
        const string sensitive = "pay/grade";
        const string other = "pay%2Fgrade";
        var fields = new JsonObject();
        definition["documentTypes"]![type] = new JsonObject { ["label"] = "Support", ["fields"] = fields };
        foreach (var field in new[] { sensitive, other })
            fields[field] = JsonNode.Parse("""{"type":"text","label":"Grade"}""");
        var workspace = await Activate(host, definition);
        using var manager = host.As("admin", "issue-admins");
        fields.Clear();
        var proposal = await StageMigration(manager, workspace, definition);
        await Write(manager, HttpMethod.Post, ProposalPath(workspace, proposal) + "/apply", new { }, HttpStatusCode.OK);
        var retired = $"/api/workspaces/{workspace}/retired-fields";
        var change = QueryHelpers.AddQueryString(retired + "/access",
            new Dictionary<string, string?> { ["typeId"] = type, ["fieldId"] = sensitive });
        await Write(manager, HttpMethod.Put, change, new { readRoles = new[] { "closer" } }, HttpStatusCode.OK);
        var policies = await manager.GetFromJsonAsync<JsonElement>(retired);
        var retained = policies.EnumerateArray().ToDictionary(p => p.GetProperty("fieldId").GetString()!);
        Assert.Equal("closer",
            Assert.Single(retained[sensitive].GetProperty("readRoles").EnumerateArray()).GetString());
        Assert.Empty(retained[other].GetProperty("readRoles").EnumerateArray());
    }
}