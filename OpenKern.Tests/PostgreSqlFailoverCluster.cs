using Npgsql;
using Xunit;

namespace OpenKern.Tests;

internal sealed class PostgreSqlFailoverCluster() : PostgreSqlRecoveryPair(false)
{
    private string? originalTimeline;

    public string StandbyConnectionString => TargetConnectionString;

    public string ClientConnectionString
    {
        get
        {
            var settings = new NpgsqlConnectionStringBuilder(SourceConnectionString);
            settings.Host = $"{settings.Host}:{settings.Port},{Target.Hostname}:{Target.GetMappedPublicPort(5432)}";
            settings.TargetSessionAttributes = "read-write";
            settings.HostRecheckSeconds = 1;
            settings.Timeout = 3;
            return settings.ConnectionString;
        }
    }

    public static async Task<PostgreSqlFailoverCluster> StartAsync(CancellationToken token)
    {
        var cluster = new PostgreSqlFailoverCluster();
        await cluster.InitializeAsync(token);
        return cluster;
    }

    public async Task EnableSynchronousStandbyAsync(CancellationToken token)
    {
        await CreateBaseBackupAsync(token);
        await StartTargetAsync("primary_conninfo = 'host=source user=postgres application_name=openkern_standby'",
            "standby.signal", token);
        await SqlAsync(SourceConnectionString, "ALTER SYSTEM SET synchronous_standby_names = 'openkern_standby'",
            token);
        await SqlAsync(SourceConnectionString, "SELECT pg_reload_conf()", token);
        await WaitForSqlAsync(SourceConnectionString, """
                                                      SELECT current_setting('synchronous_commit') = 'remote_apply' AND EXISTS (
                                                          SELECT FROM pg_stat_replication WHERE application_name = 'openkern_standby'
                                                          AND state = 'streaming' AND sync_state = 'sync' AND replay_lsn IS NOT NULL)
                                                      """, token);
        Assert.Equal("True", await SqlAsync(TargetConnectionString, "SELECT pg_is_in_recovery()", token));
        originalTimeline =
            await SqlAsync(SourceConnectionString, "SELECT timeline_id FROM pg_control_checkpoint()", token);
    }

    public async Task CrashPrimaryAsync(CancellationToken token)
    {
        await Source.StopAsync(token);
        Assert.Equal(137L, await Source.GetExitCodeAsync(token)); // Docker SIGKILL, the old writer is fenced.
    }

    public async Task<string> PromoteAsync(CancellationToken token)
    {
        Assert.NotNull(originalTimeline);
        Assert.Equal(137L, await Source.GetExitCodeAsync(token));
        await RunAsync(Target, token, "gosu", "postgres", "pg_ctl", "-D", TargetData, "-w", "promote");
        Assert.Equal("False", await SqlAsync(TargetConnectionString, "SELECT pg_is_in_recovery()", token));
        await SqlAsync(TargetConnectionString, "CHECKPOINT", token);
        Assert.NotEqual(originalTimeline,
            await SqlAsync(TargetConnectionString, "SELECT timeline_id FROM pg_control_checkpoint()", token));
        return TargetConnectionString;
    }
}