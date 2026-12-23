using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using OpenKern.Components.WorkflowAndDelivery.Workflows.Contracts;

namespace OpenKern.Components.WorkflowAndDelivery.Workflows.Configuration;

internal static class ExternalDeliveryDocumentation
{
    internal static async Task DescribeAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context,
        CancellationToken ct)
    {
        document.Info.Title = "OpenKern external delivery";
        document.Info.Version = "v1";
        document.Info.Description = "In **Integrations**, bind a destination name to your receiver's HTTPS URL " +
            "(HTTP is supported on loopback). Select that name on the workflow transition. OpenKern POSTs JSON " +
            "to the configured URL. Configure your receiver with the OpenKern base URL and workspace ID for the GET requests below.";

        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes["WebhookToken"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http, Scheme = "bearer",
            Description = "Optional token OpenKern sends to your receiver. Use the receiver's own OpenKern access token for GET requests."
        };

        var check = await context.GetOrCreateSchemaAsync(typeof(TransitionCheckMessage), cancellationToken: ct);
        var reply = await context.GetOrCreateSchemaAsync(typeof(TransitionCheckReply), cancellationToken: ct);
        var notification = await context.GetOrCreateSchemaAsync(typeof(RevisionNotificationMessage), cancellationToken: ct);
        document.Webhooks = new Dictionary<string, IOpenApiPathItem>
        {
            ["transitionCheck"] = Post("Check a transition before commit",
                "Use checkId to read the proposed transition, then answer this POST within 15 seconds. " +
                "Return the same decision for repeated deliveries of a checkId. " +
                "OpenKern retries timeouts, non-2xx responses, HTTP 202, and empty or malformed decisions while the attempt is pending.",
                check, new OpenApiResponses
                {
                    ["202"] = new OpenApiResponse { Description = "Processing is pending. OpenKern retries regardless of the body." },
                    ["2XX"] = new OpenApiResponse
                    {
                        Description = "Return one boolean accepted property. To approve, return `{\"accepted\":true}`. " +
                            "To decline, return e.g. `{\"accepted\":false,\"reason\":\"Equipment is unavailable.\"}`. " +
                            "The submitter can see the reason. Keep the body within 4 KiB.",
                        Content = JsonContent(reply)
                    }
                }, document),
            ["revisionNotification"] = Post("Receive a committed document revision",
                "Use documentId and revision to fetch the committed snapshot. Handle repeated deliveries of the same " +
                "document and revision idempotently. A failed delivery delays later revisions for this document and destination.",
                notification, new OpenApiResponses
                {
                    ["2XX"] = new OpenApiResponse { Description = "Acknowledges receipt. OpenKern ignores the response body and retries on failure." }
                }, document)
        };
    }

    private static OpenApiPathItem Post(string summary, string description, OpenApiSchema body,
        OpenApiResponses responses, OpenApiDocument document)
    {
        var path = new OpenApiPathItem();
        path.AddOperation(HttpMethod.Post, new OpenApiOperation
        {
            Summary = summary, Description = description,
            Security = [new OpenApiSecurityRequirement(), new OpenApiSecurityRequirement
                { [new OpenApiSecuritySchemeReference("WebhookToken", document)] = [] }],
            RequestBody = new OpenApiRequestBody { Required = true, Content = JsonContent(body) },
            Responses = responses
        });
        return path;
    }

    private static Dictionary<string, OpenApiMediaType> JsonContent(OpenApiSchema schema) =>
        new() { ["application/json"] = new OpenApiMediaType { Schema = schema } };
}
