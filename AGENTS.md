# Working on OpenKern

## Create or change an application

- For an application described by workspace JSON, follow [the authoring instructions](examples/AGENTS.md) and [the first application walkthrough](examples/README.md). Start from the closest example and keep application rules in the definition when the format supports them.
- Use [the configuration guide](docs/configuration.md) to distinguish host settings, public browser settings and portable definitions. Keep credentials and machine-specific settings out of version control. The local walkthrough needs no settings changes.

## Pick the behavior and its owner

- For the headless baseline, run the [two-application release walkthrough](docs/specs/headless-release.md). The [delivery roadmap](docs/roadmap.md) links the capabilities and the optional UI milestones to their acceptance scenarios.
- Incoming relationship lists and moves use the reference on the owning document. Use the same API for issues in a project and stock in a warehouse. [Relationship walkthrough](docs/api-walkthrough.md#open-a-project-and-move-an-issue)
- Shared saved views run from the active definition. Keep filter, sort, count, and pagination under the same current permissions. [Saved view walkthrough](docs/api-walkthrough.md#run-a-shared-saved-view)
- Start with the scenario that matches the task. The host supports versioned workspace proposals, active state mappings, document writes and revision history, immediate and externally checked transitions, archive and restore, field retirement and purge, and redaction and deletion of archived records. The scenarios also describe future milestones. [Behavior scenarios](docs/specs/README.md) · [Archiving across a state migration](docs/api-walkthrough.md#archive-and-restore-an-issue-through-a-state-rename) · [Retiring and purging a field](docs/api-walkthrough.md#retire-and-purge-issue-resolution) · [Redacting an issue and deleting its project](docs/api-walkthrough.md#redact-an-archived-issue-and-delete-its-project)
- Work in the owning capability under `OpenKern/Components/<Group>/<Component>/`. Keep controllers thin, use contracts for calls between components, and make writes in the component that owns the data. Host-wide registration belongs in `OpenKern/Configuration/`. [Component map and layer rules](docs/architecture.md#internal-structure)
- Follow the accepted implementation handoff. Use its decision table and acceptance cases when counting active human administrators, replaying a write by request ID, or rechecking the submitter’s permissions before a pending transition commits. [Accepted product decisions](docs/specs/implementation-handoff.md#4-accepted-product-decisions)

## Keep database access out of Business

- **`Business` must never access the database directly.** Use the component’s `DataAccess` repository interfaces for local storage and `Contracts` for other components. Add a repository operation when one is missing.
- Keep database queries, writes, raw SQL, and connections in `DataAccess` or `OpenKern/CrossCutting/Persistence/`. Never inject a `DbContext` or call EF Core, Npgsql, or ADO.NET from `Business`.
- `Business` decides which operations must commit together. Use a shared transaction service such as `SerializableWrite` to open the transaction, save changes, and commit or retry. [Shared write protocol](docs/specs/implementation-handoff.md#3-shared-write-protocol)
- Do not copy or extend existing violations. Never skip or weaken an architecture test to accommodate one.

## Verify a change

Run the affected tests first. For example, use `dotnet test OpenKern.Tests --filter FullyQualifiedName~WorkspaceSchemaTests` for schema work. For every backend change, also run `dotnet test OpenKern.Tests --filter FullyQualifiedName~ArchitectureTests`. Fix any violations introduced by your change and report any pre-existing failures.

Then run `dotnet test OpenKern.slnx` from the repository root. Rider discovers the same tests under `OpenKern.Tests`.

When changing the portable definition format, check both examples and the published schema together. Schema tests cover document structure. DefinitionExchange owns validation of references between named parts of a definition. [Workspace walkthrough](docs/specs/workspaces.md#from-a-checkout-to-two-live-workspaces)
