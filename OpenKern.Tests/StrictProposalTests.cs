using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task StrictProposalPreviewLimitsAuthorizedImpactsAndLeavesNoPendingChange()
    {
        await using var host = fixture.OpenHost(false);
        var draft = Example("issue-tracker");
        var workspace = await Activate(host, draft);
        using var steward = host.As("steward", "issue-admins", "issue-editors");
        using var configOnly = host.As("config", "issue-admins");
        var document = await CreateIssue(steward, workspace, "Private title");
        var proposals = ProposalCollection(workspace);
        var preview = proposals + "/preview?baseVersion=1";
        var fields = draft["documentTypes"]!["issue"]!["fields"]!;
        for (var i = 0; i < 26; i++)
            fields[$"note{i}"] = new JsonObject { ["label"] = $"Note {i}", ["type"] = "text", ["required"] = true };

        var review = await Write(steward, HttpMethod.Post, preview, draft, HttpStatusCode.OK);
        Assert.False(review.GetProperty("ready").GetBoolean());
        Assert.False(review.TryGetProperty("proposalId", out _));
        Assert.False(review.TryGetProperty("revision", out _));
        Assert.False(review.TryGetProperty("definition", out _));
        Assert.Equal(26, review.GetProperty("diagnosticCount").GetInt32());
        Assert.Equal(25, Diagnostics(review).Length);
        Assert.All(Diagnostics(review), row =>
        {
            Assert.Equal(document, row.GetProperty("documentId").GetGuid());
            Assert.Equal("required_field", String(row, "code"));
        });

        var hidden = await Write(configOnly, HttpMethod.Post, preview, draft, HttpStatusCode.OK);
        Assert.False(hidden.GetProperty("ready").GetBoolean());
        Assert.Equal(0, hidden.GetProperty("diagnosticCount").GetInt32());
        Assert.Empty(Diagnostics(hidden));
        Assert.DoesNotContain(document.ToString(), hidden.GetRawText());
        Assert.DoesNotContain("Private title", hidden.GetRawText());
        Assert.Empty((await steward.GetFromJsonAsync<JsonElement>(proposals)).EnumerateArray());

        var staged = await Write(steward, HttpMethod.Post, proposals + "/strict?baseVersion=1", draft,
            HttpStatusCode.Created);
        var pending = Assert.Single((await steward.GetFromJsonAsync<JsonElement>(proposals)).EnumerateArray());
        Assert.Equal(staged.GetProperty("proposalId").GetGuid(), pending.GetProperty("proposalId").GetGuid());
        var live = await steward.GetFromJsonAsync<JsonElement>($"/api/workspaces/{workspace}/definition");
        Assert.Equal(1, live.GetProperty("version").GetInt32());
        Assert.DoesNotContain("note0", live.GetRawText());
    }

    [Theory]
    [InlineData("preview")]
    [InlineData("strict")]
    public async Task StrictProposalRoutesRequireCurrentVersionAndRejectAccessChangesEvenForAdministrators(string route)
    {
        await using var host = fixture.OpenHost(false);
        var draft = Example("issue-tracker");
        draft["roles"]!["editOnly"] = JsonNode.Parse("""{"workspaceActions":["editDefinition"]}""");
        draft["claimMappings"]!.AsArray().Add(JsonNode.Parse("""{"claim":"groups","value":"writers","role":"editOnly"}"""));
        var workspace = await Activate(host, draft);
        var proposals = ProposalCollection(workspace);
        var path = proposals + "/" + route;
        var current = path + "?baseVersion=1";
        using var admin = host.As("owner", "issue-admins");
        using var editor = host.As("editor", "writers");
        using var reader = host.As("reader", "issue-reviewers");
        await Error(await reader.PostAsJsonAsync(current, draft), HttpStatusCode.Forbidden);
        await Error(await editor.PostAsJsonAsync(current, draft), HttpStatusCode.Forbidden);
        await Error(await admin.PostAsJsonAsync(path, draft), HttpStatusCode.BadRequest, "base_version_required");
        await Error(await admin.PostAsJsonAsync(path + "?baseVersion=2", draft), HttpStatusCode.Conflict, "definition_changed");
        await Error(await admin.PostAsJsonAsync(current, new { }), HttpStatusCode.UnprocessableEntity, "invalid_definition");

        async Task Denied(Action<JsonNode> edit)
        {
            var changed = draft.DeepClone();
            edit(changed);
            await Error(await admin.PostAsJsonAsync(current, changed), HttpStatusCode.Forbidden, "forbidden");
        }

        await Denied(d => d["roles"]!["reviewer"]!["workspaceActions"]!.AsArray().Add("manageRoles"));
        await Denied(d => d["claimMappings"]![0]!["value"] = "other-group");
        await Denied(d => d["documentTypes"]!["issue"]!["fields"]!["resolution"]!.AsObject().Remove("readRoles"));
        await Denied(d => d["documentTypes"]!["issue"]!["conditions"]!["assigned"]!["field"] = "title");
        Assert.Empty((await admin.GetFromJsonAsync<JsonElement>(proposals)).EnumerateArray());
    }
}
