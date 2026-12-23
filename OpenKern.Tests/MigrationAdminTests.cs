using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task ActiveMigrationRequiresAVerifiedHumanForAdminHandover()
    {
        await using var host = fixture.OpenHost(false);
        var configuration = host.Services.GetRequiredService<IConfiguration>();
        configuration["Administration:HumanClaim"] = "groups";
        configuration["Administration:HumanValue"] = "verified-person";
        var original = Example("issue-tracker");
        var workspace = await Activate(host, original);
        using var first = host.As("lukas", "issue-admins", "verified-person");
        var replacement = original.DeepClone();
        var admin = replacement["claimMappings"]!.AsArray().Single(mapping => (string?)mapping!["role"] == "admin");
        admin!["value"] = "future-admins";
        var path = ProposalPath(workspace, await StageMigration(first, workspace, replacement));

        var clock = DateTime.UtcNow.AddMinutes(-2);
        using var service = host.WithToken("automation", ["future-admins"], WorkspaceApiHost.Issuer,
            WorkspaceApiHost.Audience, clock);
        await Error(await service.GetAsync(DefinitionUrl(workspace)), HttpStatusCode.Forbidden);
        Assert.False((await first.GetFromJsonAsync<JsonElement>(path)).GetProperty("ready").GetBoolean());
        await Error(await first.ApplyReviewedAsync(path), HttpStatusCode.Conflict, "proposal_blocked");

        using var second = host.WithToken("mira", ["future-admins", "verified-person"], WorkspaceApiHost.Issuer,
            WorkspaceApiHost.Audience, clock);
        await Error(await second.GetAsync(DefinitionUrl(workspace)), HttpStatusCode.Forbidden);
        Assert.True((await first.GetFromJsonAsync<JsonElement>(path)).GetProperty("ready").GetBoolean());

        // Previously verified people from an installation's former issuer cannot
        // provide continuity under the currently trusted provider.
        await using (var connection = new NpgsqlConnection(fixture.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                "UPDATE actor_evidence SET issuer = 'https://former.example' WHERE workspace_id = $1 AND subject = 'mira'",
                connection);
            command.Parameters.AddWithValue(workspace);
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }

        Assert.False((await first.GetFromJsonAsync<JsonElement>(path)).GetProperty("ready").GetBoolean());
        await Error(await second.GetAsync(DefinitionUrl(workspace)), HttpStatusCode.Forbidden);
        var reviewed = await first.GetFromJsonAsync<JsonElement>(path);
        Assert.True(reviewed.GetProperty("ready").GetBoolean());

        // Apply must use the latest observed evidence even after a successful preview.
        using var revoked = host.WithToken("mira", ["verified-person"], WorkspaceApiHost.Issuer,
            WorkspaceApiHost.Audience, clock.AddSeconds(1));
        await Error(await revoked.GetAsync(DefinitionUrl(workspace)), HttpStatusCode.Forbidden);
        await Error(await first.ApplyReviewedAsync(path, revision: reviewed.GetProperty("revision").GetString()),
            HttpStatusCode.Conflict, "proposal_blocked");
        using var reinstated = host.WithToken("mira", ["future-admins", "verified-person"], WorkspaceApiHost.Issuer,
            WorkspaceApiHost.Audience, clock.AddSeconds(2));
        await Error(await reinstated.GetAsync(DefinitionUrl(workspace)), HttpStatusCode.Forbidden);
        await Write(first, HttpMethod.Post, path + "/apply", new { }, HttpStatusCode.OK);
        await Error(await first.GetAsync(DefinitionUrl(workspace)), HttpStatusCode.Forbidden);
        var active = await reinstated.GetFromJsonAsync<JsonElement>(DefinitionUrl(workspace));
        Assert.Equal(2, active.GetProperty("version").GetInt32());
    }
}
