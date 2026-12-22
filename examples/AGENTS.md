# Author a workspace application

Use this guide for portable workspace definitions. Follow the [repository instructions](../AGENTS.md) for kernel changes. Keep application-specific rules in the definition wherever the format supports them.

## Start with the people and their tasks

1. Identify who creates, reads and changes each record, which actions require approval, and what must be denied. Write one example of a successful operation and one that must leave the record unchanged.
2. Read the [schema](../OpenKern/wwwroot/schemas/workspace-definition.schema.json) and the closest example. Start with the [product catalog](README.md) for a single type, [Inventory](inventory.json) for compound uniqueness and stocktakes, or [Issue tracker](issue-tracker.json) for conditional access and external checks.
3. Give a new application its own file under `examples/`. Preserve the shipped examples unless the user requested changes to them. For an existing workspace, start from its current export and record the active version. Keep unrelated configuration intact.

## Write the definition

- Preserve identifiers across display label and translation changes. Resolve references within the correct document type, including field IDs, workflow states, transitions, conditions, view columns and sort keys. Put each relationship on its owning document.
- Removing an existing role requires both `manageRoles` and `assignRoles`, including for unassigned roles. Use the smallest grants that support the requested actions. Grant role management and assignment to a trusted administrator through a bootstrap claim mapping. Check document access, field restrictions and transition rights separately. Keep service identities separate from people. [Access rules](../docs/specs/access.md)
- Keep named destinations in the definition. Configure endpoints, credentials, the issuer and database separately. Use synthetic data in examples and tests. [Configuration guide](../docs/configuration.md)
- Describe any unsupported requirement and which operation would need an external service or a kernel change. Avoid invented properties, custom schema extensions and broader permissions as workarounds.

## Verify the actual file

The [editor mapping](../.vscode/settings.json) associates the schema with examples. Keep `$schema` out of the portable JSON. From the repository root, replace `catalog.json` with the file you authored.

```sh
check-jsonschema --schemafile OpenKern/wwwroot/schemas/workspace-definition.schema.json examples/catalog.json
dotnet test OpenKern.Tests --filter 'FullyQualifiedName~WorkspaceSchemaTests|FullyQualifiedName~DefinitionValidatorTests'
```

The first command requires `check-jsonschema` and checks the named file's structure. The test filter runs existing fixtures. For a new maintained example, add cases in [WorkspaceSchemaTests](../OpenKern.Tests/WorkspaceSchemaTests.cs) and [DefinitionValidatorTests](../OpenKern.Tests/DefinitionValidatorTests.cs) that load it. DefinitionExchange validates references that the schema cannot resolve. Use the [workspace walkthrough](../docs/specs/workspaces.md) for integration tests on a disposable installation.

## Review before activation

Keep the result file-only unless the user has authorized an import or deployment. Import creates a workspace or stages a proposal. Startup provisioning can activate a new workspace on first boot. For a live update, submit the full definition against its original base version. Review affected records, retiring fields, role changes, state mappings, backfills and missing destinations. Review details depend on the caller's current permissions.

Apply only when authorized, using the reviewed revision in a quoted `If-Match` header. On `412 proposal_changed`, inspect the new preview. Report the file, assumptions, required claims and bindings, successful and denied cases, checks actually run and any remaining gaps.

See the [sample request](README.md#extend-the-catalog-with-a-coding-agent) for a role change with a permitted read and a denied edit.
