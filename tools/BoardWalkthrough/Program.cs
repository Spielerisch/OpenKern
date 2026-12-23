using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.StaticWebAssets;
using Microsoft.AspNetCore.Http.Features;
using OpenKern.BoardWalkthrough.Workshop;
using OpenKern.Tests;

namespace OpenKern.BoardWalkthrough;

internal static class Walkthrough
{
    internal static int Port { get; } = int.Parse(
        Environment.GetEnvironmentVariable("OPENKERN_WALKTHROUGH_PORT") ?? "5194",
        CultureInfo.InvariantCulture);

    internal static async Task Main(string[] args)
    {
        if (args is ["--receiver"])
        {
            await ReceiverProcess.RunReceiverAsync();
            return;
        }
        var builder = WebApplication.CreateBuilder(args);
        builder.WebHost.ConfigureKestrel(server => server.ListenLocalhost(Port));
        // The standalone client owns its Blueprint, OIDC and fingerprinted framework assets.
        builder.Configuration[WebHostDefaults.StaticWebAssetsKey] = Path.Combine(AppContext.BaseDirectory,
            "OpenKern.Client.staticwebassets.runtime.json");
        StaticWebAssetsLoader.UseStaticWebAssets(builder.Environment, builder.Configuration);
        await using var identity = new LocalKeycloak();
        var fixture = WorkspaceApiFixture.ForLocalDemo();
        try
        {
            using var startup = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await Task.WhenAll(identity.StartAsync(startup.Token), fixture.InitializeAsync());
            await using var api = new WalkthroughApi(fixture.ConnectionString, identity);
            var examples = await SeedIssues.CreateAsync(api);
            var kernel = new Uri($"http://127.0.0.1:{Port}");
            Task<ReceiverProcess> StartReceiver(string client, string token) =>
                ReceiverProcess.StartAsync(new ReceiverConnection(kernel, identity.LoginFor(client), token), startup.Token);
            await using var inventory = await StartReceiver("inventory-service", api.InventoryToken);
            await SeedInventory.CreateAsync(api, inventory.Address);
            await using var booking = await StartReceiver("workshop-booking", api.BookingToken);
            await using var calendar = await StartReceiver("workshop-calendar", api.CalendarToken);
            await SeedWorkshop.CreateAsync(api, booking.Address, calendar.Address);
            using var upstream = api.Server.CreateClient();
            await using var app = builder.Build();

            await RunGatewayAsync(app, identity, upstream, api, examples);
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    private static async Task RunGatewayAsync(WebApplication app, LocalKeycloak identity, HttpClient upstream,
        WalkthroughApi api, (Guid Workspace, Guid Pending, Guid MissingApproval) examples)
    {
        // WASM loads its public connection settings from the same origin at startup.
        // Run before static asset content negotiation, including its Brotli/gzip variants.
        app.MapWhen(ctx => HttpMethods.IsGet(ctx.Request.Method) && ctx.Request.Path == "/appsettings.json",
            settings => settings.Run(ctx =>
            {
                ctx.Response.Headers.CacheControl = "no-store";
                return ctx.Response.WriteAsJsonAsync(new
                {
                    ApiBaseUrl = "api/",
                    Oidc = new
                    {
                        identity.Authority, ClientId = LocalKeycloak.BrowserClient,
                        ApiScope = LocalKeycloak.Audience
                    }
                }, ctx.RequestAborted);
            }));

        // One same-origin API gateway. The kernel authenticates the original caller on every operation.
        app.Map("/api/{**path}", Forward);
        app.MapGet("/swagger/{**path}", Forward);
        app.MapGet("/openapi/{document}.json", Forward);
        app.MapGet("/assets/openkern-theme.json", Forward);
        async Task Forward(HttpContext context)
        {
            var request = context.Request;
            using var message = new HttpRequestMessage(new HttpMethod(request.Method),
                request.Path.ToUriComponent() + request.QueryString.ToUriComponent());
            foreach (var header in new[]
                         { "Authorization", "Idempotency-Key", "If-Match", "Accept", "Accept-Language" })
                if (request.Headers.TryGetValue(header, out var values))
                    message.Headers.TryAddWithoutValidation(header, values.ToArray());

            if (context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
            {
                message.Content = new StreamContent(request.Body);
                if (request.ContentType is not null)
                    message.Content.Headers.TryAddWithoutValidation("Content-Type", request.ContentType);
            }

            using var response = await upstream.SendAsync(message, HttpCompletionOption.ResponseHeadersRead,
                context.RequestAborted);
            context.Response.StatusCode = (int)response.StatusCode;
            context.Response.ContentType = response.Content.Headers.ContentType?.ToString();
            if (response.Headers.WwwAuthenticate.Count > 0)
                context.Response.Headers.WWWAuthenticate = response.Headers.WwwAuthenticate.ToString();
            if (response.Headers.CacheControl is { } cache)
                context.Response.Headers.CacheControl = cache.ToString();
            if (response.Content.Headers.ContentDisposition is { } disposition)
                context.Response.Headers.ContentDisposition = disposition.ToString();
            if (response.Headers.Location is { } location)
                context.Response.Headers.Location =
                    location.IsAbsoluteUri ? location.PathAndQuery : location.OriginalString;
            try
            {
                await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
            }
            catch (HttpRequestException) when (context.RequestAborted.IsCancellationRequested)
            {
                // Closing a dialog can cancel its polling request after the API sent headers.
            }
        }
        var webhooks = app.MapGroup("/walkthrough");
        webhooks.AddEndpointFilter((context, next) =>
            context.HttpContext.Request.Headers.Authorization == $"Bearer {api.WebhookToken}"
                ? next(context)
                : ValueTask.FromResult<object?>(Results.Unauthorized()));
        webhooks.MapPost("/notify", () => Results.NoContent());
        webhooks.MapPost("/review", async (JsonElement envelope, CancellationToken ct) =>
        {
            if (!envelope.TryGetProperty("checkId", out var check) || !check.TryGetGuid(out var checkId))
                return Results.BadRequest();
            using var receiver = await api.ServiceClientAsync("reviewer", ct);
            using var proposed =
                await receiver.GetAsync($"/api/workspaces/{examples.Workspace}/checks/{checkId}", ct);
            if (!proposed.IsSuccessStatusCode) return Results.NotFound();
            var body = await proposed.Content.ReadFromJsonAsync<JsonElement>(ct);
            var document = body.GetProperty("documentId").GetGuid();
            if (document == examples.Pending) return Results.StatusCode(503);
            await Task.Delay(TimeSpan.FromSeconds(7), ct);
            return document == examples.MissingApproval
                ? Results.Ok(new { accepted = false, reason = "The supplier terms still need finance approval." })
                : Results.Ok(new { accepted = true });
        });
        app.MapStaticAssets("OpenKern.Client.staticwebassets.endpoints.json");
        app.MapFallbackToFile("index.html");
        app.Lifetime.ApplicationStarted.Register(() =>
            Console.WriteLine($"Demo ready at http://localhost:{Port} · Press Ctrl+C to stop."));
        await app.RunAsync();
    }
}
