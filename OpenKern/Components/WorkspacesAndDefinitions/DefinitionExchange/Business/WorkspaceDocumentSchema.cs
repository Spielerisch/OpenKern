using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Business;

internal sealed class WorkspaceDocumentSchema(IDefinitionReader definitions,
    [FromKeyedServices("documents")] IOpenApiDocumentProvider provider) : IWorkspaceOpenApi
{
    public async Task<JsonObject> ReadAsync(Guid workspaceId, string workspacePath, CancellationToken ct)
    {
        var active = await definitions.ReadAsync(workspaceId, ct);
        return await GenerateAsync(active, workspacePath, provider, ct);
    }

    internal static async Task<JsonObject> GenerateAsync(ActiveDefinition active, string workspacePath,
        IOpenApiDocumentProvider provider, CancellationToken ct)
    {
        var definition = active.Definition.Deserialize<WorkspaceDefinition>(JsonSerializerOptions.Web)!;
        var template = await provider.GetOpenApiDocumentAsync(ct);
        // Specialize a private copy. The MVC routes, media types and DTO envelopes come from the same
        // generator as the installation-wide OpenAPI document.
        var json = await template.SerializeAsync(OpenApiSpecVersion.OpenApi3_1, "json", ct);
        var document = JsonNode.Parse(json)!.AsObject();
        document["info"] = new JsonObject
        {
            ["title"] = definition.Label + " documents",
            ["version"] = active.Version.ToString(CultureInfo.InvariantCulture),
            ["description"] = "Active workspace document types. Record, field and workflow permissions apply to each request."
        };
        document["servers"] = new JsonArray(new JsonObject { ["url"] = workspacePath });

        var paths = new JsonObject();
        const string prefix = "/api/workspaces/{workspaceId}";
        foreach (var (path, entry) in document["paths"]!.AsObject())
        {
            var item = entry!.DeepClone().AsObject();
            foreach (var operation in item.Select(p => p.Value!.AsObject()))
            {
                var parameters = operation["parameters"]!.AsArray();
                parameters.Remove(parameters.Single(p => (string?)p!["name"] == "workspaceId"));
                var type = parameters.FirstOrDefault(p => string.Equals((string?)p!["name"], "typeId",
                    StringComparison.OrdinalIgnoreCase));
                if (type is not null)
                    type["schema"]!["enum"] = JsonSerializer.SerializeToNode(definition.DocumentTypes.Keys);
            }
            paths[path[prefix.Length..]] = item;
        }
        document["paths"] = paths;

        var schemas = document["components"]!["schemas"]!.AsObject();
        AddVariants(schemas, nameof(CreateDocument), definition);
        AddVariants(schemas, nameof(EditDocument), definition);
        AddVariants(schemas, nameof(DocumentView), definition);
        return document;
    }

    private static void AddVariants(JsonObject schemas, string model, WorkspaceDefinition definition)
    {
        var isRead = model == nameof(DocumentView);
        var isPatch = model == nameof(EditDocument);
        var envelope = schemas[model]!;
        var variants = new JsonArray();
        var mapping = new JsonObject();
        foreach (var (typeId, type) in definition.DocumentTypes)
        {
            // Portable IDs may contain spaces, slashes or Unicode. OpenAPI component keys may not.
            var name = typeId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')
                ? model + "." + typeId
                : model + "Utf8." + Convert.ToHexString(Encoding.UTF8.GetBytes(typeId));
            var reference = "#/components/schemas/" + name;
            variants.Add(new JsonObject { ["$ref"] = reference });

            var variant = envelope.DeepClone();
            variant["title"] = type.Label + (isRead ? " document" : isPatch ? " edit" : " creation");
            var properties = variant["properties"]!;
            properties["fields"] = Fields(type, isRead, isPatch);
            if (!isPatch)
            {
                properties["typeId"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(typeId) };
                mapping[typeId] = reference;
            }
            if (!isRead)
                variant["required"] = isPatch ? new JsonArray("fields") : new JsonArray("typeId", "fields");
            schemas.Add(name, variant);
        }
        // PATCH selects the target by document ID. A patch can match more than one type.
        var union = new JsonObject { [isPatch ? "anyOf" : "oneOf"] = variants };
        if (!isPatch)
            union["discriminator"] = new JsonObject { ["propertyName"] = "typeId", ["mapping"] = mapping };
        schemas[model] = union;
    }

    private static JsonObject Fields(DocumentTypeDefinition type, bool isRead, bool isPatch)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var (id, field) in type.Fields)
        {
            var schema = Field(field);
            if (!isRead && !field.Required)
                schema["type"] = new JsonArray((string)schema["type"]!, "null");
            if (!isRead && field.Required)
            {
                if (!isPatch) required.Add(id);
                if (field.Multiple) schema["minItems"] = 1;
                if (field.Type == "text") schema["pattern"] = @"\S";
            }
            schema["title"] = field.Label;
            properties[id] = schema;
        }
        // Read projections can omit any field. Archived snapshots can include historical fields.
        var fields = new JsonObject { ["type"] = "object", ["properties"] = properties, ["additionalProperties"] = isRead };
        if (required.Count > 0) fields["required"] = required;
        if (isPatch) fields["minProperties"] = 1;
        return fields;
    }

    private static JsonObject Field(FieldDefinition field)
    {
        if (field.Type == "reference")
        {
            var id = new JsonObject { ["type"] = "string", ["format"] = "uuid" };
            var reference = field.Multiple
                ? new JsonObject { ["type"] = "array", ["items"] = id, ["uniqueItems"] = true }
                : id;
            reference["x-target-type"] = field.TargetType;
            return reference;
        }
        return field.Type switch
        {
            "date" => new JsonObject { ["type"] = "string", ["format"] = "date" },
            "text" => new JsonObject { ["type"] = "string" },
            "quantity" => new JsonObject { ["type"] = "number" },
            "boolean" => new JsonObject { ["type"] = "boolean" },
            _ => throw new InvalidOperationException($"Unsupported workspace field type '{field.Type}'.")
        };
    }
}
