# Create your first OpenKern application

Build a product catalog with a rule you can test in two requests. A clerk can register a product, but a second product with the same SKU must fail. An administrator can configure the catalog without access to the products.

For a larger example, open [Inventory](inventory.json) to see a compound key and a stocktake approval, or [Issue tracker](issue-tracker.json) to see a shared board, assignee permissions and an external review.

## Define the catalog

Save this complete definition as `examples/catalog.json` in your working copy. Run the commands below from the repository root. This example needs no external receivers.

```json
{
  "label": "Product catalog",
  "documentTypes": {
    "product": {
      "label": "Product",
      "displayField": "name",
      "fields": {
        "sku": { "label": "SKU", "type": "text", "required": true },
        "name": { "label": "Name", "type": "text", "required": true }
      },
      "unique": [["sku"]]
    }
  },
  "roles": {
    "admin": {
      "workspaceActions": ["manageRoles", "assignRoles", "readDefinition", "editDefinition", "applyMigration"]
    },
    "clerk": {
      "documents": { "product": { "actions": ["create", "read"] } }
    }
  },
  "claimMappings": [
    { "claim": "groups", "value": "catalog-admins", "role": "admin" },
    { "claim": "groups", "value": "catalog-clerks", "role": "clerk" }
  ]
}
```

The keys `product`, `sku` and `name` are stable IDs. Change the label `SKU` to `Product code` and the uniqueness rule still refers to `sku`. Each inner array in `unique` describes one key. Compare the pair `["warehouse", "product"]` on Stock in Inventory.

## Check the file

Open the repository root in VS Code to use the [workspace schema association](../.vscode/settings.json). In Rider, associate [the same JSON schema](../OpenKern/wwwroot/schemas/workspace-definition.schema.json) with `examples/*.json` in **JSON Schema Mappings**. Keep the mapping in the editor because the definition format rejects extra root properties such as `$schema`.

With `check-jsonschema` installed, check your file locally.

```sh
check-jsonschema --schemafile OpenKern/wwwroot/schemas/workspace-definition.schema.json examples/catalog.json
```

Schema validation checks structure. The host also checks references on import. For example, `"displayField": "missing"` has the right shape but names an unknown field. The [schema tests](../OpenKern.Tests/WorkspaceSchemaTests.cs) and [definition tests](../OpenKern.Tests/DefinitionValidatorTests.cs) exercise named fixtures. Only `issue-tracker.json` and `inventory.json` ship with the host. A new file here needs its own tests and an explicit import or startup configuration.

## Stage and review

Use a [configured test installation](../docs/configuration.md). Set `OPENKERN_URL` to the host origin and `TOKEN` to an access token with workspace creation rights. Confirm the two group values match your test issuer and that a real administrator can sign in with the first group. The administrator mapping supplies both `manageRoles` and `assignRoles`.

This request creates a workspace with a pending proposal. A valid import returns `201`. For `422 invalid_definition`, follow the paths in `errors`, correct the file and try again.

```sh
curl --fail-with-body "$OPENKERN_URL/api/workspaces" \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  --data-binary @examples/catalog.json
```

Set `WORKSPACE_ID` and `PROPOSAL_ID` from the returned `workspaceId` and `proposalId`. Inspect the proposal with the same creator identity.

```sh
workspace="$OPENKERN_URL/api/workspaces/$WORKSPACE_ID"
proposal="$workspace/proposals/$PROPOSAL_ID"
curl --fail-with-body "$proposal" -H "Authorization: Bearer $TOKEN"
```

Review the returned definition, particularly the grants and claim mappings. Expect `ready`, `hasAdminMapping` and `canApply` to be true and `missingDestinations` to be empty. Set `REVISION` to the preview's `revision` string without its surrounding quotes. When you are ready to activate version 1, send the reviewed revision.

```sh
curl --fail-with-body "$proposal/apply" \
  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -H "If-Match: \"$REVISION\"" --data '{"mappings":[]}'
```

Expect `activeVersion` to be `1`. On `412 proposal_changed`, reopen the preview and review the changes before applying again.

## Try the rule

Set `CLERK_TOKEN` to an access token for a member of `catalog-clerks`. Run this command twice.

```sh
curl -i "$workspace/documents" \
  -H "Authorization: Bearer $CLERK_TOKEN" -H "Content-Type: application/json" \
  --data '{"typeId":"product","fields":{"sku":"P-1","name":"Packing sleeves"}}'
```

The first request returns `201` at revision 1. The second returns `409 unique_conflict`. These are deliberately two separate creates. To retry one write after a lost response, send the same `Idempotency-Key` UUID on both requests and keep the body identical. A caller with only the catalog admin role has no product creation grant.

To evolve the catalog, export the active definition from `GET /api/workspaces/{workspaceId}/definition/export` as an administrator. Add an optional text field and send the complete definition to `POST /api/workspaces/{workspaceId}/proposals?baseVersion=1` while version 1 is active. Review the new proposal before applying it. [Changing a live workspace](../docs/specs/workspaces.md#replacing-a-state-in-a-live-workspace) · [Instructions for coding agents](AGENTS.md)

## Extend the catalog with a coding agent

> Read `examples/AGENTS.md` and update `examples/catalog.json` to let auditors read products and their revision history. Map the new role to the `catalog-auditors` group. Preserve the existing grants and stable IDs. Validate the file, show how to test a permitted history read and a denied product edit, and leave the result ready for review without importing it.
