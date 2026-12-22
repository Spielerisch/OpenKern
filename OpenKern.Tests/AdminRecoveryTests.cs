using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task InstallationRecoveryRepairsOnlyAdministrativeAccessAndAuditsTheNewVersion()
    {
        await using var host = fixture.OpenHost(false);
        var definition = Example("issue-tracker");
        // A legacy admin role also reads business records. A recovered mapping must not inherit this grant.
        definition["roles"]!["admin"]!["documents"] = JsonNode.Parse("""{"issue":{"actions":["read"]}}""");
        var workspace = await Activate(host, definition);
        using var former = host.As("lukas", "issue-admins");
        using var locked = host.As("lukas", "renamed-admins");
        using var installer = host.As("on-call", "installation-recovery");
        using var editor = host.As("editor", "issue-editors");
        using var auditor = host.As("auditor", "issue-audit-readers");
        var issue = DocumentUrl(workspace, await CreateIssue(editor, workspace, "Confidential case"));
        var route = $"/api/workspaces/{workspace}/admin-recovery";
        var request = new
        {
            expectedVersion = 1, previousClaim = "groups", previousValue = "issue-admins", claim = "groups",
            value = "renamed-admins"
        };
        (await former.GetAsync(issue)).EnsureSuccessStatusCode();
        await Error(await locked.GetAsync(DefinitionUrl(workspace)), HttpStatusCode.Forbidden);
        await Error(await installer.PostAsJsonAsync(route, request), HttpStatusCode.Forbidden);
        var config = host.Services.GetRequiredService<IConfiguration>();
        config["AdminRecovery:Claim"] = "groups";
        config["AdminRecovery:Value"] = "installation-recovery";
        await Error(await former.GetAsync(route), HttpStatusCode.Forbidden);
        var recovery = await installer.GetFromJsonAsync<JsonElement>(route);
        Assert.Equal(1, recovery.GetProperty("version").GetInt32());
        Assert.Equal("issue-admins",
            String(Assert.Single(recovery.GetProperty("administrativeMappings").EnumerateArray()), "value"));
        Assert.False(recovery.TryGetProperty("definition", out _));
        await Error(await former.PostAsJsonAsync(route, request), HttpStatusCode.Forbidden);
        await Error(
            await installer.PostAsJsonAsync(route, new { expectedVersion = 1, claim = "groups", value = "new\0name" }),
            HttpStatusCode.UnprocessableEntity, "invalid_recovery_mapping");
        var receipt = await Write(installer, HttpMethod.Post, route, request, HttpStatusCode.OK);
        Assert.Equal(2, receipt.GetProperty("version").GetInt32());
        var role = Assert.IsType<string>(String(receipt, "roleId"));
        await Error(await installer.PostAsJsonAsync(route, request), HttpStatusCode.Conflict, "definition_changed");
        await Error(await installer.GetAsync(DefinitionUrl(workspace)), HttpStatusCode.Forbidden);
        await Error(await installer.GetAsync(issue), HttpStatusCode.Forbidden);
        await Error(await locked.GetAsync(issue), HttpStatusCode.Forbidden);
        await Error(await former.GetAsync(DefinitionUrl(workspace)), HttpStatusCode.Forbidden);
        var current = (await locked.GetFromJsonAsync<JsonElement>(DefinitionUrl(workspace))).GetProperty("definition");
        Assert.False(current.GetProperty("roles").GetProperty(role).TryGetProperty("documents", out _));
        Assert.True(JsonElement.DeepEquals(current.GetProperty("documentTypes"),
            JsonSerializer.SerializeToElement(definition["documentTypes"])));
        var path = $"/api/workspaces/{workspace}/role-assignments";
        await GrantRole(locked, path, Binding("pat", "reviewer"));
        using var assigned = host.As("pat");
        (await assigned.GetAsync(DefinitionUrl(workspace))).EnsureSuccessStatusCode();
        var auditPath = $"/api/workspaces/{workspace}/history";
        await Error(await installer.GetAsync(auditPath), HttpStatusCode.Forbidden);
        var log = await auditor.GetFromJsonAsync<JsonElement>(auditPath);
        var record = Assert.Single(log.EnumerateArray(), e => String(e, "action") == "admin_mapping_recovered");
        Assert.Equal(role, String(record, "roleId"));
        Assert.Equal(2, record.GetProperty("version").GetInt32());
        Assert.Equal("on-call", String(record, "actorSubject"));
        Assert.Equal(WorkspaceApiHost.Issuer, String(record, "actorIssuer"));
        Assert.DoesNotContain("Confidential case", log.GetRawText());
    }
}