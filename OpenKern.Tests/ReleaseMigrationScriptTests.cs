using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using OpenKern.Components.WorkspacesAndDefinitions.Workspaces.Data;
using OpenKern.CrossCutting.Persistence;
using Xunit;

namespace OpenKern.Tests;

public sealed partial class DocumentApiTests
{
    [Fact]
    public async Task StandaloneMigrationScriptAppliesTwiceAndPreservesWorkspaceData()
    {
        await using var setup = new NpgsqlConnection(fixture.ConnectionString);
        await setup.OpenAsync();
        await using var create = new NpgsqlCommand("CREATE SCHEMA release_script", setup);
        await create.ExecuteNonQueryAsync();

        var isolated = new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { SearchPath = "release_script" };
        var options = new DbContextOptionsBuilder<OpenKernDbContext>().UseNpgsql(isolated.ConnectionString).Options;
        await using var db = new OpenKernDbContext(options);
        var sql = db.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);
        await using var connection = new NpgsqlConnection(isolated.ConnectionString);
        await connection.OpenAsync();
        await using var script = new NpgsqlCommand(sql, connection);
        await script.ExecuteNonQueryAsync();

        var workspace = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
                                                       INSERT INTO workspaces (id, creator_issuer, creator_subject)
                                                       VALUES ({workspace}, 'test-issuer', 'test-subject')
                                                       """);
        await script.ExecuteNonQueryAsync();

        Assert.Equal(db.Database.GetMigrations(), await db.Database.GetAppliedMigrationsAsync());
        Assert.True(await db.Set<WorkspaceRecord>().AnyAsync(row => row.Id == workspace));
    }
}