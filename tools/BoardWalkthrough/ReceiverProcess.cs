using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Console;
using OpenKern.BoardWalkthrough.Workshop;

namespace OpenKern.BoardWalkthrough;

// Each receiver has its own loopback listener, identity, and in-memory state for this demo run.
internal sealed class ReceiverProcess(Process process, Uri address) : IAsyncDisposable
{
    internal Uri Address { get; } = address;

    internal static async Task<ReceiverProcess> StartAsync(ReceiverConnection connection, CancellationToken ct)
    {
        var executable = Environment.ProcessPath!;
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true
        };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Walkthrough).Assembly.Location);
        start.ArgumentList.Add("--receiver");
        var child = Process.Start(start) ?? throw new InvalidOperationException("Could not start the receiver.");
        try
        {
            // Stdin carries the per-run secrets. Closing it also ends the receiver when the parent goes away.
            await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(connection));
            await child.StandardInput.FlushAsync(ct);
            var ready = await child.StandardOutput.ReadLineAsync(ct);
            if (!Uri.TryCreate(ready, UriKind.Absolute, out var endpoint) || !endpoint.IsLoopback)
                throw new InvalidOperationException($"{connection.Login.ClientId} did not report a loopback endpoint.");
            return new ReceiverProcess(child, endpoint);
        }
        catch
        {
            if (!child.HasExited) child.Kill();
            child.Dispose();
            throw;
        }
    }

    internal static async Task RunReceiverAsync()
    {
        var input = Console.ReadLine() ?? throw new InvalidOperationException("Missing receiver settings.");
        var connection = JsonSerializer.Deserialize<ReceiverConnection>(input)!;
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        // Stdout carries the readiness message. Operator output goes to the Rider console on stderr.
        builder.Logging.ClearProviders();
        builder.Logging.AddSimpleConsole();
        builder.Services.Configure<ConsoleLoggerOptions>(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        await using var app = builder.Build();
        var hooks = app.MapGroup("/{workspace:guid}");
        hooks.AddEndpointFilter((context, next) =>
            context.HttpContext.Request.Headers.Authorization == $"Bearer {connection.WebhookToken}"
                ? next(context)
                : ValueTask.FromResult<object?>(Results.Unauthorized()));
        var inspector = "/inspect/" + Guid.NewGuid().ToString("N");
        string? description = null;
        void Inspect(string label, Func<IResult> read)
        {
            description = label;
            app.MapGet(inspector, (HttpContext context) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return read();
            });
        }

        switch (connection.Login.ClientId)
        {
            case "workshop-booking":
                var booking = new BookingReceiver(connection);
                app.Lifetime.ApplicationStopped.Register(booking.Dispose);
                hooks.MapPost("/check", booking.CheckAsync);
                break;
            case "workshop-calendar":
                var calendar = new CalendarReceiver(connection,
                    Environment.GetEnvironmentVariable("OPENKERN_CALENDAR_RETRY_ONCE") == "1");
                hooks.MapPost("/notify", calendar.NotifyAsync);
                Inspect("[Workshop calendar] Inspect appointments", calendar.Inspect);
                break;
            case "inventory-service":
                var inventory = new InventoryReceiver(connection.OpenAsync);
                app.Lifetime.ApplicationStopped.Register(inventory.Dispose);
                hooks.MapPost("/notify", inventory.NotifyAsync);
                Inspect("[Inventory service] Inspect stock", inventory.Inspect);
                break;
            default:
                throw new InvalidOperationException("Unknown walkthrough receiver.");
        }

        await app.StartAsync();
        var address = app.Urls.Single();
        Console.WriteLine(address);
        if (description is not null)
            Console.Error.WriteLine($"{description} at {address}{inspector}");
        await Task.WhenAny(Task.Run(Console.ReadLine), app.WaitForShutdownAsync());
        await app.StopAsync();
    }

    public async ValueTask DisposeAsync()
    {
        using (process)
        {
            process.StandardInput.Close();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill();
                await process.WaitForExitAsync();
            }
        }
    }
}
