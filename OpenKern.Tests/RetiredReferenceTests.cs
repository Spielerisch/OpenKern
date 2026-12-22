using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task RetiredReferenceChangesRequireCurrentFieldAccessAndBothTargetGrants()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        definition["documentTypes"]!["issue"]!["fields"]!["projectLink"] = JsonNode.Parse("""
            {"label":"Linked project","type":"reference","targetType":"project","readRoles":["editor","linkReader"]}
            """);
        definition["roles"]!["editor"]!["documents"]!["project"] = JsonNode.Parse("""{"actions":["create","read"]}""");
        definition["roles"]!["admin"]!["workspaceActions"]!.AsArray().Add("manageDocumentGrants");
        definition["roles"]!["linkReader"] = new JsonObject();
        definition["claimMappings"]!.AsArray()
            .Add(JsonNode.Parse("""{"claim":"groups","value":"issue-services","role":"linkReader"}"""));

        var workspace = await Activate(host, definition);
        using var owner = host.As("records", "issue-admins", "issue-editors");
        using var reader = host.As("reporting", "issue-services");
        var original = await CreateDocument(owner, workspace, "project", new { name = "Original project" });
        var replacement = await CreateDocument(owner, workspace, "project", new { name = "Replacement project" });
        var issue = await CreateDocument(owner, workspace, "issue", new { title = "Transfer", projectLink = original });
        var url = DocumentUrl(workspace, issue);
        var revisionUrl = url + "/revisions/2";
        await Write(owner, HttpMethod.Patch, url,
            new { expectedRevision = 1, fields = new { projectLink = replacement } }, HttpStatusCode.OK);
        await Write(owner, HttpMethod.Post, url + "/archive", new { expectedRevision = 2 }, HttpStatusCode.OK);
        var retired = definition.DeepClone();
        retired["documentTypes"]!["issue"]!["fields"]!.AsObject().Remove("projectLink");
        var proposal = ProposalPath(workspace, await StageMigration(owner, workspace, retired));
        await Write(owner, HttpMethod.Post, proposal + "/apply", new { }, HttpStatusCode.OK);

        async Task AssertHidden(HttpClient client)
        {
            foreach (var path in new[] { revisionUrl, url, url + "/history" })
            {
                var result = await client.GetFromJsonAsync<JsonElement>(path);
                Assert.DoesNotContain(original.ToString(), result.GetRawText());
                Assert.DoesNotContain(replacement.ToString(), result.GetRawText());
                Assert.DoesNotContain("projectLink", result.GetRawText());
                Assert.DoesNotContain("Linked project", result.GetRawText());
                Assert.Contains("Transfer", result.GetRawText());
            }
        }

        await AssertHidden(reader);
        var grantee = new { issuer = WorkspaceApiHost.Issuer, subject = "reporting" };
        using var grantReplacement =
            await owner.PutAsJsonAsync(DocumentUrl(workspace, replacement) + "/read-grants", grantee);
        Assert.Equal(HttpStatusCode.NoContent, grantReplacement.StatusCode);
        var partial = await reader.GetFromJsonAsync<JsonElement>(revisionUrl);
        Assert.Equal(replacement, partial.GetProperty("fields").GetProperty("projectLink").GetGuid());
        Assert.False(partial.GetProperty("changes").TryGetProperty("projectLink", out _));
        Assert.DoesNotContain(original.ToString(), partial.GetRawText());
        var archive = await reader.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal("Linked project", String(archive.GetProperty("fieldLabels"), "projectLink"));

        using var grantOriginal =
            await owner.PutAsJsonAsync(DocumentUrl(workspace, original) + "/read-grants", grantee);
        Assert.Equal(HttpStatusCode.NoContent, grantOriginal.StatusCode);
        var visible = await reader.GetFromJsonAsync<JsonElement>(revisionUrl);
        var change = visible.GetProperty("changes").GetProperty("projectLink");
        Assert.Equal(original, change.GetProperty("oldValue").GetGuid());
        Assert.Equal(replacement, change.GetProperty("newValue").GetGuid());

        var withoutRole = retired.DeepClone();
        withoutRole["roles"]!.AsObject().Remove("linkReader");
        var mappings = withoutRole["claimMappings"]!.AsArray();
        mappings.Remove(mappings.Single(m => m!["role"]!.GetValue<string>() == "linkReader"));
        var revoke = ProposalPath(workspace, await StageMigration(owner, workspace, withoutRole));
        await Write(owner, HttpMethod.Post, revoke + "/apply", new { }, HttpStatusCode.OK);
        await AssertHidden(reader);
    }
}
