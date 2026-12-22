using Npgsql;

namespace OpenKern.Components.WorkflowAndDelivery.Workflows.DataAccess;

internal interface IDeliveryWakeups
{
    bool IsConfigured { get; }
    Task ListenAsync(CancellationToken ct);
    Task NextCheck();
    Task NextNotification();
    Task NextDeadline();
}

internal sealed class DeliveryWakeups(IConfiguration configuration, ILogger<DeliveryWakeups> logger) : IDeliveryWakeups
{
    private readonly string? database = configuration.GetConnectionString("OpenKern");
    public bool IsConfigured => !string.IsNullOrWhiteSpace(database);

    private sealed class Signal
    {
        private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task Next => Volatile.Read(ref changed).Task;

        internal void Pulse() => Interlocked.Exchange(ref changed,
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
    }

    private Signal Checks { get; } = new();
    private Signal Notifications { get; } = new();
    private Signal Deadlines { get; } = new();

    public Task NextCheck() => Checks.Next;
    public Task NextNotification() => Notifications.Next;
    public Task NextDeadline() => Deadlines.Next;

    public async Task ListenAsync(CancellationToken ct)
    {
        // LISTEN holds a session for the lifetime of the worker. Keep the query pool available to the delivery lanes.
        var settings = new NpgsqlConnectionStringBuilder(database) { Pooling = false, Multiplexing = false };
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var connection = new NpgsqlConnection(settings.ConnectionString);
                connection.Notification += (_, message) =>
                {
                    switch (message.Payload)
                    {
                        case "transition_checks": Checks.Pulse(); break;
                        case "revision_notifications": Notifications.Pulse(); break;
                        case "transition_attempts": Deadlines.Pulse(); break;
                    }
                };
                await connection.OpenAsync(ct);
                await using var listen = new NpgsqlCommand("LISTEN openkern_workflow", connection);
                await listen.ExecuteNonQueryAsync(ct);
                // Re-read durable work after subscribing, including anything committed during a disconnect.
                Checks.Pulse();
                Notifications.Pulse();
                Deadlines.Pulse();
                while (!ct.IsCancellationRequested) await connection.WaitAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                logger.LogWarning(error, "Workflow delivery will reconnect its PostgreSQL notification listener.");
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
    }
}
