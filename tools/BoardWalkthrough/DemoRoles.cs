using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenKern.BoardWalkthrough;

// Replace the headless examples' specialized grants only in the local demo definitions.
internal static class DemoRoles
{
    internal static void Apply(JsonNode definition)
    {
        string[] read = ["read", "readHistory"];
        string[] edit = [.. read, "create", "edit", "export", "archive", "restore", "cancelTransition"];
        var roles = new JsonObject
        {
            ["admin"] = new JsonObject
            {
                ["workspaceActions"] = new JsonArray(
                    "manageRoles", "assignRoles", "readDefinition", "editDefinition", "applyMigration",
                    "administerData", "manageDestinations", "manageDocumentGrants", "readWorkspaceHistory",
                    "requestFieldPurge", "executeFieldPurge", "readDeliveries", "retryDeliveries", "skipDeliveries"),
                ["documents"] = Grants([.. edit, "redactArchived", "deleteArchived"], workflows: true)
            },
            ["editor"] = new JsonObject { ["documents"] = Grants(edit, workflows: true) },
            ["reader"] = new JsonObject { ["documents"] = Grants(read, workflows: false) }
        };
        definition["roles"] = roles;
        definition["claimMappings"] = JsonNode.Parse("""
            [
              {"claim":"groups","value":"admins","role":"admin"},
              {"claim":"groups","value":"workspace-admins","role":"admin"},
              {"claim":"groups","value":"editors","role":"editor"},
              {"claim":"groups","value":"readers","role":"reader"}
            ]
            """);

        JsonObject Grants(string[] actions, bool workflows)
        {
            var documents = new JsonObject();
            foreach (var (id, type) in definition["documentTypes"]!.AsObject())
            {
                var grant = new JsonObject { ["actions"] = JsonSerializer.SerializeToNode(actions) };
                if (workflows && type!["workflow"]?["transitions"] is JsonObject { Count: > 0 } transitions)
                    grant["transitions"] = JsonSerializer.SerializeToNode(transitions.Select(t => t.Key));
                documents[id] = grant;
            }
            return documents;
        }
    }

    internal static void AddService(JsonNode definition, string role, string subject, string documents)
    {
        definition["roles"]![role] = new JsonObject { ["documents"] = JsonNode.Parse(documents) };
        definition["claimMappings"]!.AsArray().Add(new JsonObject
        {
            ["claim"] = "sub", ["value"] = subject, ["role"] = role
        });
    }
}
