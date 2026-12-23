using System.Net;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace OpenKern.Tests;

// Accept real outbound HTTP. The test chooses when to answer each check so assertions
// about pending edits, permissions or cancellation happen before the receiver responds.
internal sealed class WorkflowReceiver : IAsyncDisposable
{
    private readonly WebApplication app;
    private readonly Channel<Check> checks = Channel.CreateUnbounded<Check>();
    private readonly Channel<Notification> notifications = Channel.CreateUnbounded<Notification>();

    private WorkflowReceiver(WebApplication app, bool holdNotifications)
    {
        this.app = app;
        app.MapPost("/check", async context =>
        {
            var envelope = await context.Request.ReadFromJsonAsync<JsonElement>(context.RequestAborted);
            var request = new Check(envelope);
            await checks.Writer.WriteAsync(request, context.RequestAborted);
            var reply = await request.Response.Task.WaitAsync(context.RequestAborted);
            context.Response.StatusCode = reply.Status;
            if (reply.RawBody is { } raw)
            {
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(raw, context.RequestAborted);
            }
            else if (reply.Accepted.HasValue)
                await context.Response.WriteAsJsonAsync(new { accepted = reply.Accepted, reason = reply.Reason },
                    context.RequestAborted);
        });
        app.MapPost("/notify", async context =>
        {
            var envelope = await context.Request.ReadFromJsonAsync<JsonElement>(context.RequestAborted);
            var delivery = new Notification(envelope);
            await notifications.Writer.WriteAsync(delivery, context.RequestAborted);
            context.Response.StatusCode = holdNotifications
                ? await delivery.Response.Task.WaitAsync(context.RequestAborted)
                : StatusCodes.Status204NoContent;
        });
    }

    public string BaseAddress => app.Urls.Single();

    public ValueTask DisposeAsync()
    {
        return app.DisposeAsync();
    }

    public static async Task<WorkflowReceiver> Start(bool holdNotifications = false)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        var receiver = new WorkflowReceiver(builder.Build(), holdNotifications);
        await receiver.app.StartAsync();
        return receiver;
    }

    public Task<Check> NextCheck()
    {
        return checks.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20));
    }

    public async Task<JsonElement> NextNotification()
    {
        return (await NextNotificationRequest()).Envelope;
    }

    public Task<Notification> NextNotificationRequest()
    {
        return notifications.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20));
    }

    internal sealed record Reply(int Status, bool? Accepted = null, string? Reason = null)
    {
        public string? RawBody { get; init; }
    }

    internal sealed record Notification(JsonElement Envelope)
    {
        public TaskCompletionSource<int> Response { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    internal sealed class Check(JsonElement envelope)
    {
        public JsonElement Envelope { get; } = envelope;
        public Guid Id => Envelope.GetProperty("checkId").GetGuid();
        public TaskCompletionSource<Reply> Response { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
