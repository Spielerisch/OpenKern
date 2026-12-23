using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.OpenApi;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Business;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using OpenKern.Components.DocumentsAndRelationships.Documents.Controller;
using Xunit;

namespace OpenKern.Tests;

public sealed class HostTests : IDisposable
{
    private readonly WebApplicationFactory<DocumentsController> host = new();

    public void Dispose()
    {
        host.Dispose();
    }

    [Fact]
    public async Task DevelopmentHostServesOpenApiDocument()
    {
        using var client = host.CreateClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var root = document.RootElement;

        Assert.StartsWith("3.", root.GetProperty("openapi").GetString());
        Assert.Equal(JsonValueKind.Object, root.GetProperty("info").ValueKind);
        Assert.Equal(JsonValueKind.Object, root.GetProperty("paths").ValueKind);
        Assert.Equal("bearer",
            root.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer").GetProperty("scheme")
                .GetString());
        Assert.True(root.GetProperty("security")[0].TryGetProperty("Bearer", out _));
    }

    [Fact]
    public async Task SwaggerRequiresTheReviewedRevisionForProposalWrites()
    {
        using var client = host.CreateClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var paths = document.RootElement.GetProperty("paths");
        const string collection = "/api/workspaces/{workspaceId}/proposals";
        const string proposal = collection + "/{proposalId}";
        foreach (var (path, method) in new[]
                 {
                     (proposal, "put"), (proposal + "/mappings", "put"), (proposal + "/backfills", "put"),
                     (proposal + "/apply", "post")
                 })
        {
            var parameters = paths.GetProperty(path).GetProperty(method).GetProperty("parameters");
            var header = Assert.Single(parameters.EnumerateArray(), p => p.GetProperty("name").GetString() == "If-Match");
            Assert.Equal("header", header.GetProperty("in").GetString());
            Assert.True(header.GetProperty("required").GetBoolean());
        }

        foreach (var (path, method) in new[] { (collection, "post"), (proposal, "get") })
            Assert.DoesNotContain("If-Match", paths.GetProperty(path).GetProperty(method).GetRawText());
    }

    [Fact]
    public async Task SwaggerServesTheExternalDeliveryContract()
    {
        using var client = host.CreateClient();
        Assert.Contains("swagger-ui", await client.GetStringAsync("/swagger/"));
        using var json = JsonDocument.Parse(await client.GetStringAsync("/openapi/external.json"));
        var root = json.RootElement;
        Assert.StartsWith("3.1.", root.GetProperty("openapi").GetString());
        var paths = root.GetProperty("paths");
        const string workspace = "/api/workspaces/{workspaceId}";
        Assert.Equal(2, paths.EnumerateObject().Count());
        Assert.True(paths.GetProperty(workspace + "/checks/{checkId}").TryGetProperty("get", out _));
        Assert.True(paths.GetProperty(workspace + "/documents/{documentId}/revisions/{revision}").TryGetProperty("get", out _));

        var webhooks = root.GetProperty("webhooks");
        var check = webhooks.GetProperty("transitionCheck").GetProperty("post");
        var notification = webhooks.GetProperty("revisionNotification").GetProperty("post");
        Assert.Equal("uuid", Properties(check.GetProperty("requestBody")).GetProperty("checkId").GetProperty("format").GetString());
        Assert.False(check.GetProperty("responses").GetProperty("202").TryGetProperty("content", out _));
        Assert.Equal("boolean", Properties(check.GetProperty("responses").GetProperty("2XX")).GetProperty("accepted").GetProperty("type").GetString());
        var notice = Properties(notification.GetProperty("requestBody"));
        Assert.Equal("uuid", notice.GetProperty("documentId").GetProperty("format").GetString());
        Assert.Equal("integer", notice.GetProperty("revision").GetProperty("type").GetString());
        Assert.Equal("int64", notice.GetProperty("revision").GetProperty("format").GetString());

        JsonElement Properties(JsonElement body)
        {
            var schema = body.GetProperty("content").GetProperty("application/json").GetProperty("schema");
            if (schema.TryGetProperty("$ref", out var reference))
                schema = root.GetProperty("components").GetProperty("schemas").GetProperty(reference.GetString()!.Split('/')[^1]);
            return schema.GetProperty("properties");
        }
    }

    [Fact]
    public async Task WorkspaceSwaggerConnectsDocumentOperationsToActiveTypeSchemas()
    {
        using var client = host.CreateClient();
        Assert.Contains("Load workspaces", await client.GetStringAsync("/swagger/workspaces/index.html"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/openapi/documents.json")).StatusCode);
        using var scope = host.Services.CreateScope();
        var provider = scope.ServiceProvider.GetRequiredKeyedService<IOpenApiDocumentProvider>("documents");
        var example = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,
            "examples", "issue-tracker.json")))!;
        example["documentTypes"]!["stock / 部品"] = JsonNode.Parse("""
            {"label":"Stock","fields":{"quantity":{"label":"On hand","type":"quantity"},
            "available":{"label":"Available","type":"boolean"},"due":{"label":"Due","type":"date"},
            "related":{"label":"Related","type":"reference","targetType":"project","multiple":true}}}
            """);
        var spec = await WorkspaceDocumentSchema.GenerateAsync(new ActiveDefinition(7,
            JsonSerializer.SerializeToElement(example)), "/tenant/api/workspaces/test", provider, default);
        Assert.Equal("7", (string?)spec["info"]!["version"]);
        Assert.Equal("/tenant/api/workspaces/test", (string?)spec["servers"]![0]!["url"]);
        var paths = spec["paths"]!;
        var list = paths["/documents"]!;
        var record = paths["/documents/{documentId}"]!;
        var schemas = spec["components"]!["schemas"]!;
        var create = Model(list["post"]!["requestBody"]!);
        Assert.Equal(3, create["oneOf"]!.AsArray().Count);
        var issue = Variant(create, "issue");
        var fields = issue["properties"]!["fields"]!;
        Assert.Equal("title", (string?)fields["required"]![0]);
        Assert.Equal("project", (string?)fields["properties"]!["project"]!["x-target-type"]);
        Assert.Equal("uuid", (string?)fields["properties"]!["project"]!["format"]);
        var stock = Variant(create, "stock / 部品")["properties"]!["fields"]!["properties"]!;
        Assert.Equal("number", (string?)stock["quantity"]!["type"]![0]);
        Assert.Equal("boolean", (string?)stock["available"]!["type"]![0]);
        Assert.Equal("date", (string?)stock["due"]!["format"]);
        Assert.Equal("uuid", (string?)stock["related"]!["items"]!["format"]);
        Assert.True((bool)stock["related"]!["uniqueItems"]!);
        Assert.Contains(list["get"]!["parameters"]!.AsArray(), p =>
            p!["schema"]!["enum"]?.AsArray().Any(id => (string?)id == "stock / 部品") == true);
        Assert.Equal(3, Model(record["patch"]!["requestBody"]!)["anyOf"]!.AsArray().Count);
        var read = Variant(Model(record["get"]!["responses"]!["200"]!), "issue");
        Assert.NotNull(read["properties"]!["documentId"]);
        Assert.Null(read["properties"]!["fields"]!["required"]);

        JsonNode Model(JsonNode body) =>
            schemas[((string)body["content"]!["application/json"]!["schema"]!["$ref"]!).Split('/')[^1]]!;
        JsonNode Variant(JsonNode union, string id) =>
            schemas[((string)union["discriminator"]!["mapping"]![id]!).Split('/')[^1]]!;
    }

    [Fact]
    public async Task EveryApiEndpointAndTheFallbackPolicyDenyAnonymousCallers()
    {
        using var client = host.CreateClient();
        using var scope = host.Services.CreateScope();
        var services = scope.ServiceProvider;
        var policies = services.GetRequiredService<IAuthorizationPolicyProvider>();
        var authorization = services.GetRequiredService<IAuthorizationService>();
        var anonymous = new ClaimsPrincipal(new ClaimsIdentity());
        var fallback = await policies.GetFallbackPolicyAsync();
        Assert.NotNull(fallback);
        Assert.False((await authorization.AuthorizeAsync(anonymous, null, fallback)).Succeeded);

        var routes = services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.TrimStart('/').StartsWith("api/", StringComparison.OrdinalIgnoreCase) ==
                        true).ToArray();
        Assert.NotEmpty(routes);
        foreach (var endpoint in routes)
        {
            Assert.True(endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null, endpoint.DisplayName);
            var policy = await AuthorizationPolicy.CombineAsync(policies,
                endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>(),
                endpoint.Metadata.GetOrderedMetadata<AuthorizationPolicy>());
            Assert.NotNull(policy);
            Assert.False((await authorization.AuthorizeAsync(anonymous, endpoint, policy)).Succeeded,
                endpoint.DisplayName);
        }

        using var response = await client.GetAsync("/api/workspaces");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains(response.Headers.WwwAuthenticate, h => h.Scheme == "Bearer");
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task DevelopmentHostServesPublishedWorkspaceSchema()
    {
        using var client = host.CreateClient();
        const string schemaPath = "schemas/workspace-definition.schema.json";
        using var served = JsonDocument.Parse(await client.GetStringAsync("/" + schemaPath));
        using var published =
            JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, schemaPath)));

        Assert.True(JsonElement.DeepEquals(published.RootElement, served.RootElement));
    }
}
