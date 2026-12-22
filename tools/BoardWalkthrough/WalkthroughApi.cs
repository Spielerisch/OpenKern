using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc.Testing;
using OpenKern.Components.DocumentsAndRelationships.Documents.Controller;

namespace OpenKern.BoardWalkthrough;

internal sealed class WalkthroughApi(string database, LocalKeycloak identity)
    : WebApplicationFactory<DocumentsController>
{
    internal string WebhookToken { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    internal string InventoryToken { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    internal string BookingToken { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    internal string CalendarToken { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    internal void SeedSubjectDirectory(Guid workspace, string type, string field)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Keycloak", "openkern-realm.json");
        using var realm = JsonDocument.Parse(File.ReadAllText(path));
        var settings = Services.GetRequiredService<IConfiguration>();
        var index = 0;
        foreach (var user in realm.RootElement.GetProperty("users").EnumerateArray())
        {
            if (!user.GetProperty("enabled").GetBoolean() || user.TryGetProperty("serviceAccountClientId", out _))
                continue;
            var entry = $"SubjectDirectories:{workspace}:{type}:{field}:{index++}";
            settings[entry + ":Subject"] = user.GetProperty("id").GetString();
            settings[entry + ":Name"] = $"{user.GetProperty("firstName").GetString()} {user.GetProperty("lastName").GetString()}";
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:OpenKern", database);
        builder.UseSetting("Authentication:Authority", identity.Authority);
        builder.UseSetting("Authentication:Audience", LocalKeycloak.Audience);
        // Only the browser client signs people in. Services use their own client credentials.
        builder.UseSetting("Administration:HumanClaim", "azp");
        builder.UseSetting("Administration:HumanValue", LocalKeycloak.BrowserClient);
        builder.UseSetting("ConnectionManagement:Claim", "groups");
        builder.UseSetting("ConnectionManagement:Value", "admins");
        builder.UseSetting("ThemeManagement:Claim", "groups");
        builder.UseSetting("ThemeManagement:Value", "admins");
        builder.UseSetting("WorkspaceCreation:Claim", "groups");
        builder.UseSetting("WorkspaceCreation:Value", "workspace-creators");
        builder.UseSetting("DocumentWrites:ReceiptKey", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        builder.UseSetting("WorkflowDelivery:RetrySeconds", "30");
        // Only this loopback development realm uses HTTP discovery.
        builder.ConfigureServices(services => services.Configure<JwtBearerOptions>(
            JwtBearerDefaults.AuthenticationScheme, options => options.RequireHttpsMetadata = false));
    }

    internal async Task<HttpClient> ServiceClientAsync(string service, CancellationToken ct = default)
    {
        var accessToken = await identity.ServiceTokenAsync(service, ct);
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return client;
    }
}
