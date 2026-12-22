using Xunit;

namespace OpenKern.Tests;

internal sealed class PostgreSqlPointInTimeCluster() : PostgreSqlRecoveryPair(true)
{
    private string? markerLsn;

    public static async Task<PostgreSqlPointInTimeCluster> StartAsync(CancellationToken token)
    {
        var cluster = new PostgreSqlPointInTimeCluster();
        await cluster.InitializeAsync(token);
        return cluster;
    }

    public async Task<string> MarkRecoveryPointAsync(CancellationToken token)
    {
        markerLsn = await SqlAsync(SourceConnectionString,
            "SELECT pg_create_restore_point('openkern_recovery_point')::text", token);
        return Assert.IsType<string>(markerLsn);
    }

    public async Task<string> RecoverAsync(CancellationToken token)
    {
        Assert.NotNull(markerLsn);
        // Include WAL for the later commits as well, so their absence proves recovery stopped at the target.
        var sealedSegment = await SqlAsync(SourceConnectionString, "SELECT pg_walfile_name(pg_switch_wal())", token);
        await WaitForSqlAsync(SourceConnectionString, """
                                                      SELECT (pg_stat_file('/drill-wal/' || $1, true)).size = pg_size_bytes(current_setting('wal_segment_size'))
                                                      """, token, Assert.IsType<string>(sealedSegment));
        await Source.StopAsync(token);
        await StartTargetAsync("""
                               restore_command = 'cp /drill-wal/%f %p'
                               recovery_target_name = 'openkern_recovery_point'
                               recovery_target_action = 'pause'
                               """, "recovery.signal", token);
        await WaitForSqlAsync(TargetConnectionString, """
                                                      SELECT pg_is_in_recovery() AND pg_get_wal_replay_pause_state() = 'paused'
                                                      AND pg_last_wal_replay_lsn() = $1::pg_lsn
                                                      """, token, markerLsn);
        await SqlAsync(TargetConnectionString, "SELECT pg_wal_replay_resume()", token);
        await WaitForSqlAsync(TargetConnectionString, "SELECT NOT pg_is_in_recovery()", token);
        return TargetConnectionString;
    }
}