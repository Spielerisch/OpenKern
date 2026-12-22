using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using OpenKern.Components.WorkflowAndDelivery.Destinations.Contracts;
using OpenKern.Components.WorkflowAndDelivery.Destinations.Data;

namespace OpenKern.Components.WorkflowAndDelivery.Destinations.Business;

internal sealed class DestinationCatalog(IConfiguration configuration, IDataProtectionProvider protection)
{
    public IEnumerable<string> DirectNames(Guid workspaceId)
    {
        return configuration.GetSection($"Destinations:{workspaceId:D}").GetChildren().Select(section => section.Key);
    }

    private IDataProtector Protector(Guid workspaceId, string name) =>
        protection.CreateProtector("OpenKern.DestinationConnection.v1", workspaceId.ToString("D"), name);

    public string Protect(Guid workspaceId, string name, DeliveryDestination connection) =>
        Protector(workspaceId, name).Protect(JsonSerializer.Serialize(connection));

    public DeliveryDestination? Effective(Guid workspaceId, string name, WorkspaceDestinationBinding? binding)
    {
        if (binding?.ProtectedConnection is not { } encrypted)
            return Resolve(workspaceId, name, binding?.TargetProfile);
        try
        {
            return JsonSerializer.Deserialize<DeliveryDestination>(Protector(workspaceId, name).Unprotect(encrypted));
        }
        catch (CryptographicException)
        {
            // A missing key disables this connection until a manager replaces or restores it.
            return null;
        }
    }

    public static Uri? ParseEndpoint(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var endpoint) &&
        (endpoint.Scheme == Uri.UriSchemeHttps || (endpoint.Scheme == Uri.UriSchemeHttp && endpoint.IsLoopback)) &&
        endpoint.Host.Length > 0 && endpoint.UserInfo.Length == 0 ? endpoint : null;

    public DeliveryDestination? Resolve(Guid workspaceId, string name, string? targetProfile)
    {
        var section = targetProfile is null ? "Destinations" : "DestinationTargets";
        var selected = targetProfile ?? name;
        // Compare whole names inside the workspace. A submitted name cannot traverse configuration sections.
        var binding = configuration.GetSection($"{section}:{workspaceId:D}").GetChildren()
            .SingleOrDefault(value => value.Key == selected);
        if (binding is null || ParseEndpoint(binding["Endpoint"]) is not { } endpoint) return null;
        return new DeliveryDestination(endpoint, binding["ReceiverSubject"], binding["ReceiverIssuer"], binding["BearerToken"]);
    }
}
