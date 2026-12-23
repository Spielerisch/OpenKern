using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Mcp;

internal sealed record Failure(string Code, string Message, int? Status = null, DefinitionIssue[]? Errors = null);

internal sealed class ToolException(Failure failure) : Exception(failure.Code)
{
    internal Failure Failure => failure;

    public static ToolException Invalid(string message) => new(new Failure("invalid_arguments", message));
}

internal sealed class OpenKernApi : IDisposable
{
    private const int MaxResponseBytes = 2 * 1024 * 1024;
    private readonly HttpClient client;
    private readonly string token;

    public OpenKernApi(Uri baseUrl, string accessToken)
    {
        token = accessToken;
        client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = !baseUrl.IsLoopback,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        })
        {
            BaseAddress = new Uri(baseUrl.AbsoluteUri.TrimEnd('/') + "/api/workspaces/"),
            Timeout = Timeout.InfiniteTimeSpan,
            DefaultRequestHeaders = { Authorization = new AuthenticationHeaderValue("Bearer", token) }
        };
    }

    public void Dispose() => client.Dispose();

    public Task<T> Get<T>(string path, CancellationToken ct) =>
        Send<T>(HttpMethod.Get, path, null, null, ct);

    public Task<T> Post<T>(string path, object body, CancellationToken ct, Guid? requestId = null) =>
        Send<T>(HttpMethod.Post, path, body, requestId, ct);

    public async Task<T> Send<T>(HttpMethod method, string path, object? body, Guid? requestId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = JsonContent.Create(body);
        if (requestId.HasValue) request.Headers.Add("Idempotency-Key", requestId.Value.ToString("D"));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw await Problem(response, ct);

        await response.Content.LoadIntoBufferAsync(MaxResponseBytes, ct);
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        using var document = JsonDocument.Parse(bytes);
        CheckForCredential(document.RootElement);
        return document.Deserialize<T>(ToolSchemas.Responses) ?? throw new JsonException();
    }

    // Reject even escaped reflections of the configured credential. Never echo a
    // raw problem, proxy response, exception, URL, header or stack trace.
    private void CheckForCredential(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                {
                    if (property.Name.Contains(token, StringComparison.Ordinal)) throw new JsonException();
                    CheckForCredential(property.Value);
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray()) CheckForCredential(item);
                break;
            case JsonValueKind.String:
                if (value.GetString()!.Contains(token, StringComparison.Ordinal)) throw new JsonException();
                break;
        }
    }

    private async Task<ToolException> Problem(HttpResponseMessage response, CancellationToken ct)
    {
        var status = (int)response.StatusCode;
        if (status == 401)
            return new(new Failure("unauthenticated", "Renew the configured sign-in and restart the server.", 401));
        if (status is 403 or 404)
            return new(new Failure("forbidden", "Unavailable to this user. Refresh discovery and check IDs.", 403));

        var fallback = new Failure("api_error", "OpenKern rejected the request. Check the API and inputs.", status);
        if (status is not (400 or 409 or 422) ||
            response.Content.Headers.ContentType?.MediaType != "application/problem+json") return new(fallback);

        try
        {
            await response.Content.LoadIntoBufferAsync(MaxResponseBytes, ct);
            using var problem = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            var root = problem.RootElement;
            CheckForCredential(root);
            if (!root.TryGetProperty("code", out var value) || value.GetString() is not { Length: > 0 and <= 64 } code ||
                !code.All(c => char.IsAsciiLetterLower(c) || c == '_')) return new(fallback);

            var message = code switch
            {
                "stale_revision" => "Re-read the document and review changes before making a new edit.",
                "definition_changed" => "Read the current definition and preview the revised change.",
                "request_id_reused" => "Use a fresh requestId for a different operation.",
                "invalid_definition" => "Fix the indicated paths in the complete candidate definition.",
                "invalid_query" => "Check visible fields, sort direction, filter operators and value types.",
                "required_field" or "invalid_field" or "field_comparison"
                    when root.TryGetProperty("detail", out var detail) &&
                         detail.GetString() is { Length: <= 500 } text => text,
                _ => "Review the current schema, permissions, document state and submitted values."
            };
            DefinitionIssue[]? issues = null;
            if (code == "invalid_definition" && root.TryGetProperty("errors", out var errors))
                issues = errors.EnumerateArray().Take(10)
                    .Select(x => x.Deserialize<DefinitionIssue>(ToolSchemas.Responses)!).ToArray();
            return new(new Failure(code, message, status, issues));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return new(fallback);
        }
    }
}
