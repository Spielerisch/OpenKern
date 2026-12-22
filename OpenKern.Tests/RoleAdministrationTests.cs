using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenKern.Components.AccessAndAdministrativeHistory.RoleAssignments.Contracts;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task DirectRolesAreWorkspaceScopedReviewedAndRevokedOnApply()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        definition["roles"]!["contractor"] = JsonNode.Parse("""
                                                            {"workspaceActions":["readDefinition"],"documents":{"issue":{"actions":["read"]}}}
                                                            """);
        definition["roles"]!["roleManager"] =
            JsonNode.Parse(
                """{"workspaceActions":["readDefinition","manageRoles","editDefinition","applyMigration"]}""");
        definition["claimMappings"]!.AsArray()
            .Add(JsonNode.Parse("""{"claim":"groups","value":"role-managers","role":"roleManager"}"""));
        var workspace = await Activate(host, definition);
        var neighbor = await Activate(host, definition);
        using var admin = host.As("owner", "issue-admins");
        using var manager = host.As("manager", "role-managers");
        using var reviewer = host.As("reviewer", "issue-reviewers");
        using var editor = host.As("editor", "issue-editors");
        using var human = host.As("pat");
        using var client = host.As("robot");
        using var auditor = host.As("auditor", "issue-audit-readers");
        var document = DocumentUrl(workspace, await CreateIssue(editor, workspace, "Customer escalation"));
        var path = $"/api/workspaces/{workspace}/role-assignments";
        var pat = Binding("pat", "contractor");
        var robot = Binding("robot", "contractor");
        await Error(await manager.PutAsJsonAsync(path, pat), HttpStatusCode.Forbidden);
        await Error(await admin.PutAsJsonAsync(path, pat with { Issuer = "https://untrusted.example" }),
            HttpStatusCode.UnprocessableEntity);
        await Error(await admin.PutAsJsonAsync(path, pat with { Subject = "not\0storable" }),
            HttpStatusCode.UnprocessableEntity,
            "invalid_assignment");
        await Error(await human.GetAsync(document), HttpStatusCode.Forbidden);
        await GrantRole(admin, path, pat);
        await GrantRole(admin, path, pat);
        await GrantRole(admin, path, robot);
        Assert.Equal("Customer escalation",
            String((await human.GetFromJsonAsync<JsonElement>(document)).GetProperty("fields"), "title"));
        (await client.GetAsync(DefinitionUrl(workspace))).EnsureSuccessStatusCode();
        await Error(await human.GetAsync(DefinitionUrl(neighbor)), HttpStatusCode.Forbidden);
        var candidate = definition.DeepClone();
        candidate["roles"]!.AsObject().Remove("contractor");
        await Error(await manager.PostAsJsonAsync(ProposalCollection(workspace), candidate), HttpStatusCode.Forbidden);
        var id = await StageMigration(admin, workspace, candidate);
        var proposal = ProposalPath(workspace, id);
        Assert.Empty((await reviewer.GetFromJsonAsync<JsonElement>(proposal)).GetProperty("affectedAssignments")
            .EnumerateArray());
        var preview = await admin.GetFromJsonAsync<JsonElement>(proposal);
        Assert.Equal(new[] { "pat", "robot" },
            preview.GetProperty("affectedAssignments").EnumerateArray().Select(a => String(a, "subject")).ToArray());
        Assert.True(preview.GetProperty("ready").GetBoolean());
        await Error(await manager.PostAsJsonAsync(proposal + "/apply", new { }), HttpStatusCode.Forbidden);
        await GrantRole(admin, path, pat with { RoleId = "receiver" });
        await Write(admin, HttpMethod.Post, proposal + "/apply", new { }, HttpStatusCode.OK);
        (await human.GetAsync(document)).EnsureSuccessStatusCode();
        await Error(await human.GetAsync(DefinitionUrl(workspace)), HttpStatusCode.Forbidden);
        await Error(await client.GetAsync(document), HttpStatusCode.Forbidden);
        var remaining = Assert.Single((await admin.GetFromJsonAsync<RoleAssignment[]>(path))!);
        Assert.Equal(pat with { RoleId = "receiver" }, remaining);
        var log = await auditor.GetFromJsonAsync<JsonElement>($"/api/workspaces/{workspace}/history");
        var revoked = log.EnumerateArray().Where(e => String(e, "action") == "role_revoked").ToArray();
        Assert.Equal(2, revoked.Length);
        Assert.Equal(new[] { "pat", "robot" }, revoked.Select(e => String(e, "targetSubject")).Order().ToArray());
        Assert.All(revoked, e =>
        {
            Assert.Equal("contractor", String(e, "roleId"));
            Assert.Equal("owner", String(e, "actorSubject"));
            Assert.Equal(id, e.GetProperty("proposalId").GetGuid());
        });
        Assert.Equal(3, log.EnumerateArray().Count(e => String(e, "action") == "role_assigned"));
    }

    [Fact]
    public async Task LastVerifiedHumanSurvivesDirectAssignmentHandoverAndConcurrentRevocation()
    {
        await using var host = fixture.OpenHost(false);
        var config = host.Services.GetRequiredService<IConfiguration>();
        config["Administration:HumanClaim"] = "groups";
        config["Administration:HumanValue"] = "verified-human";
        var definition = Example("issue-tracker");
        definition["roles"]!["manager"] =
            JsonNode.Parse(
                """{"workspaceActions":["readDefinition","manageRoles","editDefinition","applyMigration"]}""");
        definition["roles"]!["assigner"] = JsonNode.Parse("""{"workspaceActions":["assignRoles"]}""");
        var workspace = await Activate(host, definition);
        var path = $"/api/workspaces/{workspace}/role-assignments";
        using var first = host.As("lukas", "issue-admins", "verified-human");
        using var service = host.As("integration");
        using var second = host.As("mira", "verified-human");
        using var third = host.As("kim", "verified-human");
        foreach (var subject in new[] { "integration", "mira", "kim" })
        foreach (var role in new[] { "manager", "assigner" })
            await GrantRole(first, path, Binding(subject, role));
        var mappings = definition["claimMappings"]!.AsArray();
        mappings.Remove(mappings.Single(m => (string?)m!["role"] == "admin"));
        var proposal = ProposalPath(workspace, await StageMigration(first, workspace, definition));
        (await service.GetAsync(DefinitionUrl(workspace))).EnsureSuccessStatusCode();
        await Error(await first.PostAsJsonAsync(proposal + "/apply", new { }), HttpStatusCode.Conflict,
            "proposal_blocked");
        (await second.GetAsync(DefinitionUrl(workspace))).EnsureSuccessStatusCode();
        await Write(first, HttpMethod.Post, proposal + "/apply", new { }, HttpStatusCode.OK);
        await Error(await first.GetAsync(DefinitionUrl(workspace)), HttpStatusCode.Forbidden);
        await Error(await Send(second, HttpMethod.Delete, path, Binding("mira", "assigner")), HttpStatusCode.Conflict,
            "last_administrator");
        (await third.GetAsync(DefinitionUrl(workspace))).EnsureSuccessStatusCode();
        var responses = await Task.WhenAll(Send(second, HttpMethod.Delete, path, Binding("mira", "assigner")),
            Send(third, HttpMethod.Delete, path, Binding("kim", "assigner")));
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.NoContent);
        await Error(Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict),
            HttpStatusCode.Conflict, "last_administrator");
    }

    [Fact]
    public async Task ARevokedDirectRoleCancelsAPendingExternalCheck()
    {
        await using var receiver = await WorkflowReceiver.Start();
        await using var host = fixture.OpenHost();
        var workspace = await Activate(host, Example("issue-tracker"), receiver);
        var path = $"/api/workspaces/{workspace}/role-assignments";
        using var admin = host.As("owner", "issue-admins");
        using var user = host.As("integration");
        using var reviewer = host.As("reviewer", "issue-editors");
        var assignment = Binding("integration", "editor");
        await GrantRole(admin, path, assignment);
        var document = DocumentUrl(workspace, await CreateIssue(user, workspace, "Review fix"));
        await Transition(user, document, "start", 1);
        var attempt = await Write(user, HttpMethod.Post, document + "/transitions/close",
            new { expectedRevision = 2, fields = new { resolution = "complete" } }, HttpStatusCode.Accepted);
        var check = await receiver.NextCheck();
        Assert.Equal(HttpStatusCode.NoContent, (await Send(admin, HttpMethod.Delete, path, assignment)).StatusCode);
        check.Response.SetResult(new WorkflowReceiver.Reply(200, true));
        var result = await WaitForAttempt(reviewer,
            document + "/attempts/" + attempt.GetProperty("attemptId").GetGuid(), "cancelled");
        Assert.Equal("permission_revoked", String(result, "reason"));
        Assert.Equal(2, Revision(await reviewer.GetFromJsonAsync<JsonElement>(document)));
    }

    private static RoleAssignment Binding(string subject, string roleId)
    {
        return new RoleAssignment(WorkspaceApiHost.Issuer, subject, roleId);
    }

    private static async Task GrantRole(HttpClient client, string path, RoleAssignment assignment)
    {
        using var granted = await client.PutAsJsonAsync(path, assignment);
        Assert.True(granted.StatusCode == HttpStatusCode.NoContent, await granted.Content.ReadAsStringAsync());
    }
}