using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Mcp;

internal static class ToolSchemas
{
    private static readonly JsonSerializerOptions Inputs = new(JsonSerializerDefaults.Strict)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver().WithAddedModifier(info =>
        {
            // A condition uses either field or system. Unary operators and actor comparisons omit value.
            if (info.Type == typeof(ViewCondition))
                foreach (var property in info.Properties)
                    property.IsRequired = property.Name == "operator";
        })
    };

    internal static readonly JsonSerializerOptions Responses = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    };

    internal static T Read<T>(JsonElement args)
    {
        T input;
        try
        {
            input = args.Deserialize<T>(Inputs) ?? throw new JsonException();
        }
        catch (JsonException)
        {
            throw ToolException.Invalid("Check required arguments, exact names and JSON types against the tool schema.");
        }
        foreach (var p in args.EnumerateObject())
        {
            if (p.Name is "workspaceId" or "documentId" or "requestId" && p.Value.GetGuid() == Guid.Empty ||
                p.Name is "expectedRevision" or "baseVersion" && p.Value.GetInt64() <= 0 ||
                p.Name is "typeId" or "viewId" or "transition" or "ownerType" or "field" &&
                p.Value.GetString() is { Length: 0 or > 1024 })
                throw ToolException.Invalid("Use nonempty IDs (up to 1024 characters) and positive versions/revisions.");
        }
        return input;
    }

    internal static JsonElement Input<T>()
    {
        var schema = Inputs.GetJsonSchemaAsNode(typeof(T), new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = (context, node) =>
            {
                // The exporter also looks at positional constructor parameters even when IsRequired is false.
                if (context.TypeInfo.Type == typeof(ViewCondition) && node["properties"] is not null)
                    node["required"] = new JsonArray("operator");
                if (node is JsonObject obj && context.PropertyInfo is { } property)
                {
                    if (property.Name == "limit")
                    {
                        obj["minimum"] = 1;
                        obj["maximum"] = typeof(T) == typeof(History) ? 20 : 50;
                    }
                    if (property.Name == "offset") obj["minimum"] = 0;
                    if (property.Name is "expectedRevision" or "baseVersion" or "before") obj["minimum"] = 1;
                    if (property.Name == "direction") obj["enum"] = new JsonArray("asc", "desc");
                    if (property.Name == "match") obj["enum"] = new JsonArray("all", "any");
                }
                return node;
            }
        });
        return JsonSerializer.SerializeToElement(schema);
    }

    internal static JsonElement Output<T>()
    {
        // Keep properties at the root so generated local $refs still resolve. Structured tool
        // errors must satisfy outputSchema as well, including on handshake-based clients.
        var exporter = new JsonSchemaExporterOptions { TreatNullObliviousAsNonNullable = true };
        var schema = Responses.GetJsonSchemaAsNode(typeof(T), exporter).AsObject();
        var success = new JsonObject();
        if (schema.Remove("required", out var required)) success["required"] = required;
        if (typeof(T) == typeof(Links))
            success["required"] = new JsonArray("relationships", "items", "total");
        schema["anyOf"] = new JsonArray(success, Responses.GetJsonSchemaAsNode(typeof(Failure), exporter));
        return JsonSerializer.SerializeToElement(schema);
    }
}
