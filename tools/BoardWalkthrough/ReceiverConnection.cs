using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace OpenKern.BoardWalkthrough;

internal sealed record ServiceLogin(string Authority, string ClientId, string ClientSecret)
{
    internal async Task<string> TokenAsync(HttpClient client, CancellationToken ct)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials", ["client_id"] = ClientId, ["client_secret"] = ClientSecret
        });
        using var response = await client.PostAsync(Authority + "/protocol/openid-connect/token", form, ct);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        return body.GetProperty("access_token").GetString()!;
    }
}

internal sealed record RevisionNotice(Guid DocumentId, long Revision);

internal sealed record ReceiverConnection(Uri Kernel, ServiceLogin Login, string WebhookToken)
{
    internal async Task<HttpClient> OpenAsync(CancellationToken ct)
    {
        using var identity = new HttpClient();
        var token = await Login.TokenAsync(identity, ct);
        return new HttpClient
        {
            BaseAddress = Kernel,
            DefaultRequestHeaders = { Authorization = new AuthenticationHeaderValue("Bearer", token) }
        };
    }
}
