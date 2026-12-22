using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task RetiredFieldVisibilityCanBeRevisedForAHistoricalArchiveState()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        var type = definition["documentTypes"]!["issue"]!;
        var link = type["fields"]!["project"]!;
        link["readStates"] = new JsonArray("todo", "inReview");
        link["showRestrictedIds"] = true;
        var workspace = await Activate(host, definition);
        using var owner = host.As("author", "issue-editors");
        using var manager = host.As("policy", "issue-admins");
        using var reporting = host.As("reporting", "issue-services");
        var project = await CreateDocument(owner, workspace, "project", new { name = "Private project" });
        var issue = await CreateDocument(owner, workspace, "issue", new { title = "Held for review", project });
        var document = DocumentUrl(workspace, issue);
        await Transition(owner, document, "start", 1);
        await Transition(owner, document, "review", 2);
        await Write(owner, HttpMethod.Post, document + "/archive", new { expectedRevision = 3 }, HttpStatusCode.OK);

        type["fields"]!.AsObject().Remove("project");
        foreach (var view in definition["views"]!.AsObject()) view.Value!["card"]!.AsObject().Remove("group");
        type["fields"]!.AsObject().Remove("resolution");
        var workflow = type["workflow"]!;
        workflow["states"]!.AsObject().Remove("inReview");
        workflow["transitions"]!.AsObject().Remove("review");
        workflow["transitions"]!.AsObject().Remove("resume");
        workflow["transitions"]!["close"]!.AsObject().Remove("requiredFields");
        definition["roles"]!["editor"]!["documents"]!["issue"]!["transitions"] = new JsonArray("start", "close");
        var proposal = ProposalPath(workspace, await StageMigration(manager, workspace, definition));
        await Write(manager, HttpMethod.Post, proposal + "/apply", new { }, HttpStatusCode.OK);
        var policy = $"/api/workspaces/{workspace}/retired-fields/issue/project/access";
        var roles = new[] { "receiver" };
        await Error(await reporting.PutAsJsonAsync(policy, new { readRoles = roles }), HttpStatusCode.Forbidden);
        await Error(await manager.PutAsJsonAsync(policy, new { readRoles = roles, readStates = new[] { "unknown" } }),
            HttpStatusCode.UnprocessableEntity, "invalid_read_states");
        await Error(await manager.PutAsJsonAsync(policy.Replace("/project/", "/resolution/", StringComparison.Ordinal),
                new { readRoles = roles, showRestrictedIds = true }), HttpStatusCode.UnprocessableEntity,
            "invalid_reference_policy");
        var roleEdit = await Write(manager, HttpMethod.Put, policy, new { readRoles = roles }, HttpStatusCode.OK);
        Assert.True(roleEdit.GetProperty("showRestrictedIds").GetBoolean());
        Assert.Equal(new[] { "inReview", "todo" },
            roleEdit.GetProperty("readStates").EnumerateArray().Select(s => s.GetString()).Order().ToArray());

        async Task CheckVisibility(HttpClient client, bool visible)
        {
            foreach (var path in new[] { document, document + "/revisions/1", document + "/revisions/4" })
            {
                var view = await client.GetFromJsonAsync<JsonElement>(path);
                if (visible)
                {
                    Assert.Equal(project, view.GetProperty("fields").GetProperty("project").GetGuid());
                    Assert.Equal(project,
                        Assert.Single(view.GetProperty("restrictedReferences").GetProperty("project").EnumerateArray())
                            .GetGuid());
                }
                else
                {
                    Assert.False(view.GetProperty("fields").TryGetProperty("project", out _));
                    Assert.DoesNotContain(project.ToString(), view.GetRawText());
                }

                Assert.DoesNotContain("Private project", view.GetRawText());
            }
        }

        await CheckVisibility(reporting, true);
        await Write(manager, HttpMethod.Put, policy, new { readStates = new[] { "todo" } }, HttpStatusCode.OK);
        await CheckVisibility(reporting, false);
        await Write(manager, HttpMethod.Put, policy,
            new { readRoles = roles, readStates = new[] { "inReview" }, showRestrictedIds = false }, HttpStatusCode.OK);
        await CheckVisibility(reporting, false);
        var final = new { showRestrictedIds = true };
        await Write(manager, HttpMethod.Put, policy, final, HttpStatusCode.OK);
        await Write(manager, HttpMethod.Put, policy, final, HttpStatusCode.OK);
        await CheckVisibility(reporting, true);

        await using var restarted = fixture.OpenHost(false);
        using var auditor = restarted.As("auditor", "issue-audit-readers");
        var history = await auditor.GetFromJsonAsync<JsonElement>($"/api/workspaces/{workspace}/history");
        var changes = history.EnumerateArray().Where(e => String(e, "action") == "retired_field_policy_changed")
            .ToArray();
        Assert.Equal(4, changes.Length);
        var stateChange = changes[2];
        Assert.Equal("policy", String(stateChange, "actorSubject"));
        Assert.Equal("todo", Assert.Single(stateChange.GetProperty("previousReadStates").EnumerateArray()).GetString());
        Assert.Equal("inReview", Assert.Single(stateChange.GetProperty("readStates").EnumerateArray()).GetString());
        Assert.True(stateChange.GetProperty("previousShowRestrictedIds").GetBoolean());
        Assert.False(stateChange.GetProperty("showRestrictedIds").GetBoolean());
        Assert.False(changes[3].GetProperty("previousShowRestrictedIds").GetBoolean());
        Assert.True(changes[3].GetProperty("showRestrictedIds").GetBoolean());
        Assert.DoesNotContain(project.ToString(), history.GetRawText());
    }
}