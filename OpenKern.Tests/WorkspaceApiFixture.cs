using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using OpenKern.Components.DocumentsAndRelationships.Documents.Controller;
using OpenKern.CrossCutting.Persistence;
using Testcontainers.PostgreSql;
using Xunit;

namespace OpenKern.Tests;

public sealed class WorkspaceApiFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer database;
    private readonly RSA signingKey = RSA.Create(2048);

    public WorkspaceApiFixture() : this(loopbackOnly: false) { }

    public static WorkspaceApiFixture ForLocalDemo() => new(loopbackOnly: true);

    private WorkspaceApiFixture(bool loopbackOnly)
    {
        var builder = new PostgreSqlBuilder("postgres:18.6");
        if (loopbackOnly)
            builder = builder.WithCreateParameterModifier(c =>
                c.HostConfig!.PortBindings["5432/tcp"][0].HostIP = "127.0.0.1");
        database = builder.Build();
    }

    public string ConnectionString => database.GetConnectionString();

    public async Task InitializeAsync()
    {
        await database.StartAsync();
        await using var host = OpenHost(false);
        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OpenKernDbContext>().Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        signingKey.Dispose();
        await database.DisposeAsync();
    }

    internal WorkspaceApiHost OpenHost(bool deliveryEnabled = true)
    {
        return new WorkspaceApiHost(ConnectionString, new RsaSecurityKey(signingKey) { KeyId = "test-issuer" },
            deliveryEnabled);
    }
}

internal sealed class WorkspaceApiHost(string connectionString, SecurityKey signingKey, bool deliveryEnabled)
    : WebApplicationFactory<DocumentsController>
{
    internal const string Issuer = "https://issuer.example.test";
    internal const string Audience = "openkern-acceptance";
    private static readonly string ReceiptKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    internal Dictionary<string, string> StartupSettings { get; } = [];
    internal int DeliveryRetrySeconds { get; set; } = 1;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:OpenKern", connectionString);
        builder.UseSetting("Authentication:Authority", Issuer);
        builder.UseSetting("Authentication:Audience", Audience);
        builder.UseSetting("ThemeManagement:Claim", "groups");
        builder.UseSetting("ThemeManagement:Value", "theme-managers");
        builder.UseSetting("WorkspaceCreation:Claim", "groups");
        builder.UseSetting("WorkspaceCreation:Value", "workspace-creators");
        builder.UseSetting("DocumentWrites:ReceiptKey", ReceiptKey);
        builder.UseSetting("WorkflowDelivery:Enabled", deliveryEnabled.ToString());
        builder.UseSetting("WorkflowDelivery:RetrySeconds",
            DeliveryRetrySeconds.ToString(CultureInfo.InvariantCulture));
        foreach (var (key, value) in StartupSettings) builder.UseSetting(key, value);
        builder.ConfigureServices(services =>
            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                var metadata = new OpenIdConnectConfiguration { Issuer = Issuer };
                metadata.SigningKeys.Add(signingKey);
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(metadata);
            }));
    }

    public HttpClient As(string subject, params string[] groups)
    {
        return WithToken(subject, groups, Issuer, Audience);
    }

    public HttpClient WithToken(string subject, string[] groups, string issuer, string audience)
    {
        return WithToken(subject, groups, issuer, audience, DateTime.UtcNow);
    }

    public HttpClient WithToken(string subject, string[] groups, string issuer, string audience, DateTime issuedAt)
    {
        var claims = new ClaimsIdentity([new Claim("sub", subject)]);
        claims.AddClaims(groups.Select(group => new Claim("groups", group)));
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Subject = claims,
            IssuedAt = issuedAt,
            Expires = DateTime.UtcNow.AddMinutes(10),
            SigningCredentials = new SigningCredentials(signingKey, SecurityAlgorithms.RsaSha256)
        };
        var token = new JsonWebTokenHandler().CreateToken(descriptor);
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public void Bind(Guid workspaceId, params string[] names)
    {
        var configuration = Services.GetRequiredService<IConfiguration>();
        foreach (var name in names)
            configuration[$"Destinations:{workspaceId}:{name}:Endpoint"] = $"https://receiver.example.test/{name}";
    }
}
