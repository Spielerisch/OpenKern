using System.Net.Http.Json;
using System.Text.Json;

namespace OpenKern.Tests;

// Setup for acceptance tests and the local walkthrough. Race tests pass the same
// inspected revision to both requests, including when one finishes first.
public static class ProposalRequests
{
    public static Task<HttpResponseMessage> ApplyReviewedAsync(this HttpClient client, string path,
        object? body = null, string? revision = null)
    {
        return SendAsync(client, HttpMethod.Post, path + "/apply", path, body ?? new { }, revision);
    }

    internal static Task<HttpResponseMessage> PutReviewedAsync(this HttpClient client, string url, object body)
    {
        var path = url.EndsWith("/mappings", StringComparison.Ordinal) || url.EndsWith("/backfills", StringComparison.Ordinal)
            ? url[..url.LastIndexOf('/')]
            : url;
        return SendAsync(client, HttpMethod.Put, url, path, body, null);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url,
        string path, object body, string? revision)
    {
        revision ??= (await client.GetFromJsonAsync<JsonElement>(path)).GetProperty("revision").GetString();
        using var request = new HttpRequestMessage(method, url);
        request.Headers.IfMatch.ParseAdd($"\"{revision}\"");
        request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }
}
