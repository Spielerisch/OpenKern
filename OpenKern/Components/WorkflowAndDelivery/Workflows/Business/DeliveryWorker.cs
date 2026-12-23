using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using OpenKern.Components.WorkflowAndDelivery.Destinations.Contracts;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;
using OpenKern.Components.WorkflowAndDelivery.Workflows.Contracts;
using OpenKern.Components.WorkflowAndDelivery.Workflows.DataAccess;
using OpenKern.CrossCutting.Authentication;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.WorkflowAndDelivery.Workflows.Business;

internal sealed class DeliveryWorker(
    IServiceScopeFactory scopes,
    IHttpClientFactory clients,
    IDeliveryWakeups wakeups,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<DeliveryWorker> logger) : BackgroundService
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(1);

    private readonly TimeSpan rescan =
        TimeSpan.FromMilliseconds(Math.Max(25, configuration.GetValue("WorkflowDelivery:PollMilliseconds", 60_000)));

    private readonly TimeSpan retry =
        TimeSpan.FromSeconds(Math.Max(1, configuration.GetValue("WorkflowDelivery:RetrySeconds", 5)));

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("WorkflowDelivery:Enabled", true) || !wakeups.IsConfigured)
            return Task.CompletedTask;
        // Independent lanes let unrelated documents proceed while a receiver considers a check.
        return Task.WhenAll(wakeups.ListenAsync(stoppingToken),
            LoopAsync(DeliverOneAsync<ICheckDeliveryQueue>, wakeups.NextCheck, stoppingToken),
            LoopAsync(DeliverOneAsync<ICheckDeliveryQueue>, wakeups.NextCheck, stoppingToken),
            LoopAsync(DeliverOneAsync<INotificationDeliveryQueue>, wakeups.NextNotification, stoppingToken),
            LoopAsync(DeliverOneAsync<INotificationDeliveryQueue>, wakeups.NextNotification, stoppingToken),
            LoopAsync(ExpireAsync, wakeups.NextDeadline, stoppingToken));
    }

    private async Task LoopAsync(Func<CancellationToken, Task<DateTimeOffset?>> step, Func<Task> nextSignal,
        CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // Capture before reading so a commit racing the query cannot be lost.
                var changed = nextSignal();
                var due = await step(ct);
                var delay = due.HasValue ? due.Value - clock.GetUtcNow() : rescan;
                if (delay > TimeSpan.Zero)
                {
                    try { await changed.WaitAsync(delay < rescan ? delay : rescan, clock, ct); }
                    catch (TimeoutException) { } // A scheduled retry, deadline or recovery scan is due.
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                // A migration or the database may be unavailable at host startup. Durable leases expire after a crash.
                logger.LogWarning(error, "Workflow delivery will resume when the database operation can complete.");
                await Task.Delay(TimeSpan.FromSeconds(1), clock, ct);
            }
        }
    }

    private async Task<DateTimeOffset?> DeliverOneAsync<TQueue>(CancellationToken ct) where TQueue : class, IDeliveryQueue
    {
        await using var scope = scopes.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<TQueue>();
        var now = clock.GetUtcNow();
        var claim = await queue.ClaimOrScheduleAsync(now, now + LeaseDuration, ct);
        if (claim.Delivery is not { } delivery) return claim.NextAvailableAt;

        var destinations = scope.ServiceProvider.GetRequiredService<IDeliveryDestinations>();
        var target = await destinations.ResolveAsync(delivery.WorkspaceId, delivery.Destination, ct);
        delivery = delivery with { SentTo = target };
        var decision = target is null ? null : await SendAsync(delivery, target, ct);
        if (decision is null)
        {
            await queue.RetryAsync(delivery, clock.GetUtcNow() + retry, ct);
            return now;
        }

        try
        {
            await queue.FinishAsync(delivery, decision.Value.Accepted, decision.Value.Reason, ct);
        }
        catch (IssuerMetadataUnavailableException error)
        {
            logger.LogWarning(error,
                "Pending transition authorization will retry when issuer metadata becomes available.");
            await queue.RetryAsync(delivery, clock.GetUtcNow() + retry, ct);
        }

        return now;
    }

    private async Task<(bool Accepted, string? Reason)?> SendAsync(LeasedDelivery delivery, DeliveryDestination target,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, target.Endpoint);
        request.Content = delivery.Revision is { } revision
            ? JsonContent.Create(new RevisionNotificationMessage(delivery.DocumentId, revision))
            : JsonContent.Create(new TransitionCheckMessage(delivery.Id));
        if (!string.IsNullOrEmpty(target.BearerToken))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", target.BearerToken);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RequestTimeout);
        try
        {
            using var client = clients.CreateClient("OpenKern.Delivery");
            using var reply = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!reply.IsSuccessStatusCode) return null;
            if (delivery.Revision.HasValue) return (true, null);
            // HTTP 202 can acknowledge queued work even when its payload says "accepted".
            if (reply.StatusCode == HttpStatusCode.Accepted) return null;
            await reply.Content.LoadIntoBufferAsync(4096, timeout.Token);
            var body = await reply.Content.ReadAsByteArrayAsync(timeout.Token);
            if (body.Length == 0) return null;
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("accepted", out var flag) ||
                flag.ValueKind is not (JsonValueKind.False or JsonValueKind.True)) return null;
            // A response with conflicting decisions is retried rather than treating the last member as approval.
            if (json.RootElement.EnumerateObject().Count(property => property.NameEquals("accepted")) != 1) return null;
            var reason = json.RootElement.TryGetProperty("reason", out var message) &&
                         message.ValueKind == JsonValueKind.String
                ? message.GetString()
                : null;
            return (flag.GetBoolean(), reason?.Replace("\0", string.Empty));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        } // An escaped, unpaired surrogate is not a usable reason.
    }

    private async Task<DateTimeOffset?> ExpireAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var outcomes = scope.ServiceProvider.GetRequiredService<IAttemptOutcomes>();
        var next = await outcomes.NextDeadlineAsync(ct);
        if (next is null || next > clock.GetUtcNow()) return next;
        var transaction = scope.ServiceProvider.GetRequiredService<SerializableWrite>();
        await transaction.RunAsync<IAttemptOutcomes, bool>(async (service, token) =>
        {
            await service.ExpireAsync(token);
            return true;
        }, ct);
        return next;
    }
}
