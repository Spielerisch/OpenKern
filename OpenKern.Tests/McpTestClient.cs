using System.Reflection;
using ModelContextProtocol.Client;

namespace OpenKern.Tests;

internal static class McpTestClient
{
    // Launch from the standalone build. The test host's ASP.NET shared framework
    // omits files that are required for an independent console application.
    internal static string Server => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
        "../../../../OpenKern.Mcp/bin", typeof(McpTestClient).Assembly
            .GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration, "net10.0/OpenKern.Mcp.dll"));

    internal static async Task<McpClient> StartAsync(Uri baseAddress, string token, bool writes = false,
        bool proposals = false, int seconds = 30, Action<string>? stderr = null)
    {
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Command = "dotnet",
            Arguments = [Server],
            EnvironmentVariables = new Dictionary<string, string?>
            {
                ["OpenKern__BaseUrl"] = baseAddress.AbsoluteUri,
                ["OpenKern__AccessToken"] = token,
                ["OpenKern__AllowDocumentWrites"] = writes.ToString(),
                ["OpenKern__AllowProposals"] = proposals.ToString(),
                ["OpenKern__TimeoutSeconds"] = seconds.ToString()
            },
            StandardErrorLines = stderr
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        return await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
    }
}
