using System.Security.Cryptography;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;
using DotNet.Testcontainers.Volumes;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace OpenKern.Tests;

// Both drills start the second server from a verified physical copy on independent storage.
internal abstract class PostgreSqlRecoveryPair : IAsyncDisposable
{
    private const string Image = "postgres:18.6";
    protected const string TargetData = "/var/lib/postgresql/drill";
    protected readonly PostgreSqlContainer Source;
    protected readonly IContainer Target;
    private readonly INetwork network = new NetworkBuilder().Build();
    private readonly IVolume? walArchive;

    protected PostgreSqlRecoveryPair(bool archive)
    {
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var source = new PostgreSqlBuilder(Image)
            .WithUsername("postgres").WithPassword(password).WithDatabase("openkern")
            .WithNetwork(network).WithNetworkAliases("source")
            .WithCommand(new OverwriteEnumerable<string>(["-c", "fsync=on", "-c", "full_page_writes=on"]));
        var target = new ContainerBuilder(Image)
            .WithEntrypoint("sleep").WithCommand("infinity")
            .WithPortBinding(5432, true).WithNetwork(network)
            .WithEnvironment("PGPASSWORD", password);

        if (archive)
        {
            walArchive = new VolumeBuilder().Build();
            source = source.WithVolumeMount(walArchive, "/drill-wal")
                .WithCommand("-c", "archive_mode=on", "-c",
                    "archive_command=if test -f /drill-wal/%f; then cmp %p /drill-wal/%f; else cp %p /drill-wal/%f.tmp && mv /drill-wal/%f.tmp /drill-wal/%f; fi");
            target = target.WithVolumeMount(walArchive, "/drill-wal", AccessMode.ReadOnly);
        }
        else
        {
            source = source.WithCommand("-c", "synchronous_commit=remote_apply")
                .WithCreateParameterModifier(parameters => parameters.StopSignal = "SIGKILL");
        }

        Source = source.Build();
        Target = target.Build();
    }

    public string SourceConnectionString { get; private set; } = null!;

    protected string TargetConnectionString => new NpgsqlConnectionStringBuilder(SourceConnectionString)
    {
        Host = Target.Hostname, Port = Target.GetMappedPublicPort(5432)
    }.ConnectionString;

    public async ValueTask DisposeAsync()
    {
        try
        {
            await Task.WhenAll(Target.DisposeAsync().AsTask(), Source.DisposeAsync().AsTask());
        }
        finally
        {
            await Task.WhenAll(network.DisposeAsync().AsTask(),
                walArchive?.DisposeAsync().AsTask() ?? Task.CompletedTask);
        }
    }

    protected async Task InitializeAsync(CancellationToken token)
    {
        try
        {
            await network.CreateAsync(token);
            if (walArchive is not null) await walArchive.CreateAsync(token);
            await Task.WhenAll(Source.StartAsync(token), Target.StartAsync(token));
            // Docker releases the primary's published port mapping when the source is fenced.
            SourceConnectionString = Source.GetConnectionString();
            if (walArchive is not null) await RunAsync(Source, token, "chown", "postgres:postgres", "/drill-wal");
            await RunAsync(Source, token, "sh", "-ec",
                """echo "host replication postgres samenet scram-sha-256" >> "$PGDATA/pg_hba.conf" """);
            await SqlAsync(SourceConnectionString, "SELECT pg_reload_conf()", token);
            Assert.Equal("on", await SqlAsync(SourceConnectionString, "SHOW fsync", token));
            Assert.Equal("on", await SqlAsync(SourceConnectionString, "SHOW full_page_writes", token));
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    public async Task CreateBaseBackupAsync(CancellationToken token)
    {
        await RunAsync(Target, token, "gosu", "postgres", "pg_basebackup", "-h", "source", "-U", "postgres",
            "-D", TargetData, "--checkpoint=fast", "--wal-method=stream", "--no-password");
        await RunAsync(Target, token, "gosu", "postgres", "pg_verifybackup", TargetData);
    }

    protected async Task StartTargetAsync(string settings, string signalFile, CancellationToken token)
    {
        await RunAsync(Target, token, "gosu", "postgres", "sh", "-ec",
            """printf '%s\n' "$1" >> "$2/postgresql.auto.conf"; touch "$2/$3" """,
            "configure-recovery", settings, TargetData, signalFile);
        await RunAsync(Target, token, "gosu", "postgres", "sh", "-ec",
            """pg_ctl -D "$1" -l /tmp/recovery.log -w start || { cat /tmp/recovery.log >&2; exit 1; }""",
            "start-recovery", TargetData);
    }

    protected static async Task RunAsync(IContainer server, CancellationToken token, params string[] args)
    {
        var result = await server.ExecAsync(args, token);
        Assert.True(result.ExitCode == 0, $"{args[0]} exited {result.ExitCode}: {result.Stderr} {result.Stdout}");
    }

    protected static async Task<string?> SqlAsync(string connectionString, string sql, CancellationToken token,
        string? argument = null)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var command = new NpgsqlCommand(sql, connection);
        if (argument is not null) command.Parameters.AddWithValue(argument);
        return (await command.ExecuteScalarAsync(token))?.ToString();
    }

    protected static async Task WaitForSqlAsync(string connectionString, string predicate, CancellationToken token,
        string? argument = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            while (await SqlAsync(connectionString, predicate, timeout.Token, argument) != "True")
                await Task.Delay(100, timeout.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException($"PostgreSQL did not satisfy {predicate}");
        }
    }
}