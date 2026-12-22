using System.Security.Cryptography;
using System.Text;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace OpenKern.BoardWalkthrough;

internal sealed class LocalKeycloak : IAsyncDisposable
{
    internal const string Audience = "openkern-api";
    internal const string BrowserClient = "openkern-browser";
    private readonly IContainer _container;
    private readonly HttpClient _http = new();

    private readonly Dictionary<string, string> _secrets = new()
    {
        ["bootstrap"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
        ["reviewer"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
        ["inventory-service"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
        ["workshop-booking"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
        ["workshop-calendar"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32))
    };

    internal LocalKeycloak()
    {
        var realm = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Keycloak", "openkern-realm.json"));
        realm = realm.Replace("__browser_origin__", $"http://localhost:{Walkthrough.Port}", StringComparison.Ordinal);
        foreach (var (client, secret) in _secrets)
            realm = realm.Replace($"__{client}_secret__", secret, StringComparison.Ordinal);

        _container = new ContainerBuilder("quay.io/keycloak/keycloak:26.8.2")
            .WithCommand("start-dev", "--import-realm")
            .WithPortBinding(8080, true)
            .WithCreateParameterModifier(c => c.HostConfig!.PortBindings["8080/tcp"][0].HostIP = "127.0.0.1")
            .WithResourceMapping(Encoding.UTF8.GetBytes(realm), "/opt/keycloak/data/import/openkern-realm.json")
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(check =>
                check.ForPort(8080).ForPath("/realms/openkern/.well-known/openid-configuration")))
            .Build();
    }

    internal string Authority => $"http://localhost:{_container.GetMappedPublicPort(8080)}/realms/openkern";

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _container.DisposeAsync();
    }

    internal Task StartAsync(CancellationToken ct)
    {
        return _container.StartAsync(ct);
    }

    internal ServiceLogin LoginFor(string client) => new(Authority, client, _secrets[client]);

    internal Task<string> ServiceTokenAsync(string client, CancellationToken ct) => LoginFor(client).TokenAsync(_http, ct);
}
