using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenKern.Components.WorkflowAndDelivery.Destinations.Contracts;

namespace OpenKern.Client.Components.WorkflowAndDelivery.Destinations.DataAccess;

internal sealed class DestinationClient(HttpClient api)
{
    private static string Path(Guid workspaceId) => $"workspaces/{workspaceId:D}/destinations/connections";

    public async Task<DestinationConnection[]> ReadAsync(Guid workspaceId, CancellationToken ct) =>
        await api.GetFromJsonAsync(Path(workspaceId), ConnectionJson.Default.DestinationConnectionArray, ct)
            ?? throw new JsonException("Missing destination list.");

    public async Task<DestinationConnection> SaveAsync(Guid workspaceId, SaveConnection input, CancellationToken ct)
    {
        using var response = await api.PutAsJsonAsync(Path(workspaceId), input, ConnectionJson.Default.SaveConnection, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(ConnectionJson.Default.DestinationConnection, ct)
            ?? throw new JsonException("Missing saved connection.");
    }

    public async Task ResetAsync(Guid workspaceId, ResetConnection input, CancellationToken ct)
    {
        using var response = await api.PostAsJsonAsync(Path(workspaceId) + "/reset", input, ConnectionJson.Default.ResetConnection, ct);
        response.EnsureSuccessStatusCode();
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(DestinationConnection[]))]
[JsonSerializable(typeof(SaveConnection))]
[JsonSerializable(typeof(ResetConnection))]
internal partial class ConnectionJson : JsonSerializerContext;
