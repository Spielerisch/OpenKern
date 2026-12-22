using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using OpenKern.CrossCutting.Persistence;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task RetirementUpgradeKeepsLegacyDeclinesReadableUnderCurrentFieldRights()
    {
        await using var setup = new NpgsqlConnection(fixture.ConnectionString);
        await setup.OpenAsync();
        await using var create = new NpgsqlCommand("CREATE SCHEMA retirement_upgrade", setup);
        await create.ExecuteNonQueryAsync();
        var isolated = new NpgsqlConnectionStringBuilder(fixture.ConnectionString)
            { SearchPath = "retirement_upgrade" };
        var options = new DbContextOptionsBuilder<OpenKernDbContext>().UseNpgsql(isolated.ConnectionString).Options;
        await using var db = new OpenKernDbContext(options);
        await db.Database.MigrateAsync("20261126104742_DocumentArchives");

        var workspace = Guid.NewGuid();
        var document = Guid.NewGuid();
        var declined = Guid.NewGuid();
        var pending = Guid.NewGuid();
        // Use the two-field definition from the legacy installation regardless of what the current example ships.
        const string definition = """
                                  {
                                    "label": "Legacy issues",
                                    "documentTypes": { "issue": { "label": "Issue", "fields": {
                                      "title": { "label": "Title", "type": "text" },
                                      "resolution": { "label": "Resolution", "type": "text", "readRoles": ["editor"] }
                                    }, "workflow": { "initialState": "inProgress", "states": { "inProgress": "In Progress", "done": "Done" },
                                      "transitions": { "close": { "label": "Close", "from": "inProgress", "to": "done", "checks": ["issue-review"] } }
                                    } } },
                                    "roles": {
                                      "admin": { "workspaceActions": ["manageRoles","assignRoles"] },
                                      "editor": { "documents": { "issue": { "actions": ["read","readHistory"], "transitions": ["close"] } } },
                                      "restorer": { "documents": { "issue": { "actions": ["read","readHistory","restore"] } } }
                                    },
                                    "claimMappings": [
                                      { "claim": "groups", "value": "issue-admins", "role": "admin" },
                                      { "claim": "groups", "value": "issue-editors", "role": "editor" },
                                      { "claim": "groups", "value": "issue-restorers", "role": "restorer" }
                                    ]
                                  }
                                  """;
        const string fields = """{"title":"Review the fix"}""";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
                                                       INSERT INTO workspaces (id, creator_issuer, creator_subject) VALUES ({workspace}, {WorkspaceApiHost.Issuer}, 'admin');
                                                       INSERT INTO definition_versions (workspace_id, version, definition) VALUES ({workspace}, 1, {definition}::jsonb);
                                                       INSERT INTO active_definitions (workspace_id, version) VALUES ({workspace}, 1);
                                                       INSERT INTO documents (workspace_id, document_id, type_id, revision, fields, state, write_fence)
                                                       VALUES ({workspace}, {document}, 'issue', 2, {fields}::jsonb, 'inProgress', 2);
                                                       INSERT INTO transition_attempts
                                                           (id, workspace_id, document_id, type_id, base_revision, transaction_id, source_state, target_state,
                                                            issuer, subject, created_at, status, reason, finished_at, edits, proposed_fields)
                                                       VALUES
                                                           ({declined}, {workspace}, {document}, 'issue', 2, 'close', 'inProgress', 'done',
                                                            {WorkspaceApiHost.Issuer}, 'editor', now(), 'declined', 'Legacy receiver reply', now(), NULL, NULL),
                                                           ({pending}, {workspace}, {document}, 'issue', 2, 'close', 'inProgress', 'done',
                                                            {WorkspaceApiHost.Issuer}, 'editor', now(), 'pending', NULL, NULL, {fields}::jsonb, {fields}::jsonb)
                                                       """);
        await db.Database.MigrateAsync();

        await using var inspect = new NpgsqlConnection(isolated.ConnectionString);
        await inspect.OpenAsync();
        await using var query =
            new NpgsqlCommand("SELECT proposed_field_ids FROM transition_attempts WHERE id = $1", inspect);
        query.Parameters.AddWithValue(pending);
        Assert.Equal(new[] { "title" }, (string[])(await query.ExecuteScalarAsync())!);
        query.Parameters[0].Value = declined;
        Assert.Equal(new[] { "resolution", "title" },
            ((string[])(await query.ExecuteScalarAsync())!).Order().ToArray());

        using var key = RSA.Create(2048);
        await using var host = new WorkspaceApiHost(isolated.ConnectionString,
            new RsaSecurityKey(key) { KeyId = "upgrade" }, false);
        var path = DocumentUrl(workspace, document) + "/attempts/" + declined;
        using var editor = host.As("editor", "issue-editors");
        Assert.Equal("Legacy receiver reply", String(await editor.GetFromJsonAsync<JsonElement>(path), "reason"));
        using var restricted = host.As("editor", "issue-restorers");
        Assert.Equal("receiver_declined", String(await restricted.GetFromJsonAsync<JsonElement>(path), "reason"));
    }
}