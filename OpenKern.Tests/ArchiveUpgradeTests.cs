using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using OpenKern.CrossCutting.Persistence;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task ArchiveUpgradeKeepsExistingDocumentsActiveAndRequiresExplicitGrants()
    {
        // This schema belongs only to this test in the throwaway PostgreSQL container.
        await using var setup = new NpgsqlConnection(fixture.ConnectionString);
        await setup.OpenAsync();
        await using var createSchema = new NpgsqlCommand("CREATE SCHEMA archive_upgrade", setup);
        await createSchema.ExecuteNonQueryAsync();
        var isolated = new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { SearchPath = "archive_upgrade" };
        using var key = RSA.Create(2048);
        await using var host = new WorkspaceApiHost(isolated.ConnectionString,
            new RsaSecurityKey(key) { KeyId = "upgrade-test" }, false);
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenKernDbContext>();
        await db.Database.MigrateAsync("20261126103203_ActiveWorkspaceMigrations");

        var definition = Example("inventory");
        // Seed using the historical schema. The current HTTP host requires all current migrations.
        var workspace = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
                                                       INSERT INTO workspaces (id, creator_issuer, creator_subject) VALUES ({workspace}, {WorkspaceApiHost.Issuer}, 'admin');
                                                       INSERT INTO definition_versions (workspace_id, version, definition) VALUES ({workspace}, 1, {definition.ToJsonString()}::jsonb);
                                                       INSERT INTO active_definitions (workspace_id, version) VALUES ({workspace}, 1);
                                                       """);
        var document = Guid.NewGuid();
        var fields = """{"name":"West"}""";
        var changes = """{"name":{"oldValue":null,"newValue":"West"}}""";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
                                                       INSERT INTO documents (workspace_id, document_id, type_id, revision, fields, write_fence)
                                                       VALUES ({workspace}, {document}, 'warehouse', 1, {fields}::jsonb, 1)
                                                       """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
                                                       INSERT INTO document_history (workspace_id, document_id, revision, action, actor_issuer, actor_subject, recorded_at, fields, changes)
                                                       VALUES ({workspace}, {document}, 1, 'create', {WorkspaceApiHost.Issuer}, 'operator', now(), {fields}::jsonb, {changes}::jsonb)
                                                       """);

        await db.Database.MigrateAsync();
        host.Bind(workspace, "inventory-service");
        using var caller = host.As("operator", "inventory-counters", "inventory-admins");
        var url = DocumentUrl(workspace, document);
        var current = await caller.GetFromJsonAsync<JsonElement>(url);
        Assert.False(current.GetProperty("archived").GetBoolean());
        Assert.Equal(1, Revision(current));
        Assert.Equal("West", String(current.GetProperty("fields"), "name"));
        await Error(await caller.PostAsJsonAsync(url + "/archive", new { expectedRevision = 1 }),
            HttpStatusCode.Forbidden);

        var actions = definition["roles"]!["counter"]!["documents"]!["warehouse"]!["actions"]!.AsArray();
        foreach (var action in new[] { "archive", "restore", "readHistory" }) actions.Add(action);
        var proposal = await StageMigration(caller, workspace, definition);
        await Write(caller, HttpMethod.Post, ProposalPath(workspace, proposal) + "/apply", new { }, HttpStatusCode.OK);
        await Write(caller, HttpMethod.Post, url + "/archive", new { expectedRevision = 1 }, HttpStatusCode.OK);
        await Write(caller, HttpMethod.Post, url + "/restore", new { expectedRevision = 2 }, HttpStatusCode.OK);
        var history = await caller.GetFromJsonAsync<JsonElement>(url + "/history");
        Assert.Equal(new[] { "create", "archive", "restore" },
            history.EnumerateArray().Select(e => String(e, "action")));
        Assert.All(history.EnumerateArray(),
            entry => Assert.Equal("West", String(entry.GetProperty("fields"), "name")));
    }
}