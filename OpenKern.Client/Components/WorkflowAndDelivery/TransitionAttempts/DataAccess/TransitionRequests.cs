using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;

namespace OpenKern.Client.Components.WorkflowAndDelivery.TransitionAttempts.DataAccess;

public sealed class TransitionRequests(HttpClient api)
{
    public async Task<DocumentWriteResult> SubmitAsync(Guid workspace, Guid document, string transition,
        RunTransition command, Guid requestId, CancellationToken ct)
    {
        var path =
            $"workspaces/{workspace:D}/documents/{document:D}/transitions?transition={Uri.EscapeDataString(transition)}";
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Add("Idempotency-Key", requestId.ToString("D"));
        request.Content = JsonContent.Create(command, TransitionJson.Default.RunTransition);
        using var response = await api.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(TransitionJson.Default.DocumentWriteResult, ct)
               ?? throw new JsonException("Missing transition receipt.");
    }

    public async Task CancelAsync(Guid workspace, Guid document, Guid attempt, CancellationToken ct)
    {
        var path = $"workspaces/{workspace:D}/documents/{document:D}/attempts/{attempt:D}/cancel";
        using var response = await api.PostAsync(path, null, ct);
        response.EnsureSuccessStatusCode();
    }

    public async Task<AttemptDetails?> OutcomeAsync(Guid workspace, Guid document, Guid attempt, CancellationToken ct)
    {
        using var response =
            await api.GetAsync($"workspaces/{workspace:D}/documents/{document:D}/attempts/{attempt:D}", ct);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(TransitionJson.Default.AttemptDetails, ct)
               ?? throw new JsonException("Missing attempt result.");
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(RunTransition))]
[JsonSerializable(typeof(DocumentWriteResult))]
[JsonSerializable(typeof(AttemptDetails))]
[JsonSerializable(typeof(Dictionary<string, JsonElement>))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(bool))]
internal partial class TransitionJson : JsonSerializerContext;
