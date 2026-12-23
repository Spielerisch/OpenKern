# OpenKern target architecture

## System view

OpenKern is a headless ASP.NET Core modular monolith. Each workspace definition describes an application. REST controllers serve API consumers and the standalone Blazor WebAssembly client. Components share a PostgreSQL database. A background worker delivers integration checks and notifications to external services. For example, the kernel records an approved stocktake, and an external inventory service calculates the adjustment and submits a separate stock update. [Product requirements](requirements.md)

The headless specifications describe the observable results for each capability and the two end-to-end examples. [Behavior and acceptance scenarios](specs/README.md)

The host serves initial workspace import, proposal inspection, activation, and definition readback through authenticated controllers. It publishes development OpenAPI and the workspace schema at `/schemas/workspace-definition.schema.json`. `Program.cs` calls the host’s service registration in `OpenKern/Configuration/` and assembles the HTTP pipeline. [Contributor walkthrough](specs/workspaces.md#from-a-checkout-to-two-live-workspaces)

```text
REST client → Controller → Contracts → Business → DataAccess → PostgreSQL
                                         └─ calls other components through Contracts
```

The host and browser client depend on OpenKern.Shared for workspace API models and portable validation. The client follows the same capability groups and uses BlazorBlueprint for its interface. [Frontend architecture and component inventory](frontend-architecture.md)

[OpenKern.Mcp](mcp.md) is a standalone stdio server for agent clients. It uses the public models in OpenKern.Shared and calls the REST API under one configured identity. The host owns all authorization decisions and writes. The adapter limits the available operations and never exposes activation.

## Internal structure

In Rider, expand `OpenKern → Components`. The five folders match the groups in the component ownership tables below. Each component lives at `OpenKern/Components/<Group>/<Component>/` and contains the layers it needs. For example, `Components/DocumentsAndRelationships/Documents/Contracts/` holds the Documents contracts. The folders define namespaces within the single OpenKern assembly.

| Layer | Responsibility and dependency rule |
| --- | --- |
| `Configuration` | Keep the component’s typed settings, option binding, and service registration together. Register business services against their contracts and repositories against their local interfaces. The host calls each component’s registration as it is implemented. |
| `Controller` | Bind REST requests and return HTTP responses. Every application dependency comes from a `Contracts` namespace, including calls into the controller’s own component. |
| `Contracts` | Publish service interfaces and their request and result types for any component to use. Keep HTTP and EF Core types out of signatures. |
| `Business` | Implement contracts, decide policy and define transaction boundaries. Call other components through their contracts and local storage through `DataAccess` interfaces. Map records to contract types here. Never access the database directly. |
| `Data` | Define owned persistence entities. Keep each entity’s EF Core mapping in `Data/Mappings/`. Other components may reference the entities in read-only projections. The owning component controls every write. |
| `DataAccess` | Keep repository interfaces and implementations together. Execute queries, locks and owned mutations here using shared persistence. Read foreign records only through the read-only query surface. |

Keep database contexts, provider calls, SQL and connections in `DataAccess` or `CrossCutting/Persistence`. Business uses `SerializableWrite` for operations that must commit together. For check and attempt reads, keep the `RepeatableRead` scope open through authorization and the final projection so all participating readers see one snapshot.

[`ArchitectureTests`](../OpenKern.Tests/ArchitectureTests.cs) inspects compiled Business types in the host and Shared for direct dependencies on the context, EF Core, Npgsql and ADO.NET. Review component ownership and query boundaries separately. [Verification commands](../AGENTS.md#verify-a-change)

Host-wide settings types and registrations belong in `OpenKern/Configuration/`. Deployment values use the standard ASP.NET Core `appsettings*.json` files and environment overrides. The business component `Components/WorkspacesAndDefinitions/Configuration/` owns versioned workspace definitions.

## Component ownership

### Workspaces and definitions

| Component | Responsibility |
| --- | --- |
| Workspaces | Own workspace identity and creation. Enforce installation creation policy and stage the first definition through DefinitionProposals. On apply, Configuration activates version 1 and its Admin mapping. |
| StartupProvisioning | Remember the last processed startup input. Create a missing workspace through Workspaces or stage changed input through DefinitionProposals. Identical input preserves local edits. |
| Configuration | Own definition versions and the active-version pointer. Serve rules by version and retain stable identifiers and access policies for retired fields. |
| DefinitionExchange | Publish the JSON schema and translate between JSON and the definition model. Route imports to workspace creation or proposal staging. Export destinations by name. |
| DefinitionProposals | Own a proposal’s base version, candidate definition, and mappings. Use DocumentValidation to evaluate all active documents against the candidate. Use Authorization under the live definition to project the results for each reviewer. |
| DefinitionMigrations | Coordinate explicit application. Recheck the proposal against live data and ask each owner to apply its changes in one transaction. |

### Access and administrative history

| Component | Responsibility |
| --- | --- |
| Authorization | Decide whether an actor may perform an action. Read current rules, workspace roles, and direct grants through read-only projections. Require a matching grant and every applicable restriction. |
| RoleAssignments | Own role assignments to people and clients. Check that an active human retains both role-management and assignment rights when assignments or definitions change. |
| DocumentGrants | Grant and revoke direct permissions on individual documents. Record each change in WorkspaceHistory. Authorization evaluates these grants alongside role grants. |
| AdminRecovery | Coordinate repair of a locked-out workspace’s Admin mapping under the installation recovery permission. Call Configuration to write the mapping and WorkspaceHistory to audit it. Recovery grants no document access. |
| WorkspaceHistory | Own the administrative audit trail and permission-checked reads. Append action metadata in the originating transaction so it survives erasure of business values. |

### Documents and relationships

| Component | Responsibility |
| --- | --- |
| Documents | Own reads and writes of the current document, including field values, links, workflow state, archive flag, and revision counter. Coordinate supporting owners through their contracts. |
| DocumentNumbers | Issue numbers from a per-type sequence within each workspace. Keep issued numbers reserved across prefix changes and document deletion. |
| DocumentHistory | Own revision snapshots and field changes. Serve exact revisions through Documents under current document, history, and field permissions. |
| DocumentArchives | Own snapshots of field names, values, and state at archival. Supply the snapshot to Documents for restoration with corrections under the live definition. |
| DocumentValidation | Check proposed values against save or transition rules from Configuration. Evaluate the selected definition version and return field-level violations. |
| RelationshipRules | Decide whether a proposed link is eligible and whether a target purge is blocked or leaves a deleted marker. Evaluate the relationship definition and supplied target facts. |
| Relationships | Read forward and reverse links from the owning field and apply target visibility. Edits from either side go through Documents, which checks field-edit and target-read permissions and consults RelationshipRules. |
| ArchivedRecordErasure | Coordinate authorized redaction or deletion of one archived record through its storage owners. Check RelationshipRules before deletion and record the action in WorkspaceHistory. |
| RetiredFieldPurges | Own workspace-wide purge requests for retired fields. Check request and execution rights independently and coordinate erasure through the owners of stored values. |

### Workflow and delivery

| Component | Responsibility |
| --- | --- |
| Workflows | Resolve a named transaction against the current state. Return its destination and required validations, checks, and notifications from the selected definition. |
| TransitionAttempts | Own proposed edits, outstanding decisions, deadlines, and outcomes for pending transitions. Documents checks for an active attempt before allowing edits. |
| CheckDelivery | Own the check outbox. Send check IDs to assigned receivers, retry unavailable receivers, and return their decisions to the document operation. |
| NotificationDelivery | Own the notification outbox. Deliver committed revision IDs in order per document and destination, retry until acknowledgment, and audit authorized skips. |
| Destinations | Bind destination names to environment-specific endpoints, receiver identities, and credential references under the destination-management permission. |

### Queries and export

| Component | Responsibility |
| --- | --- |
| Views | Execute shared views from Configuration. Apply permissions before filtering, sorting, and counting. Expose paged and streaming results through the same contract. |
| Search | Look up immutable document numbers and search configured text fields. Scope projections to the workspace and requested archive status. A match or excerpt requires access to both the document and matching field. |
| Exports | Stream a view as CSV beyond the page boundary. Check the additional export permission and consume the Views contract, which rechecks row and field access as it streams. |

## Cross-cutting concerns

`OpenKern/CrossCutting/` groups shared services under `Authentication/`, `Persistence/`, and `ErrorHandling/`. Transaction and concurrency support belong in `Persistence/`.

- **Authentication** validates tokens from the installation’s trusted OpenID Connect provider. A request-scoped service exposes the effective actor and claims to business services. Authorization decides what that actor may do in the workspace.
- **Persistence** provides EF Core access to PostgreSQL. Central read functions use `AsNoTracking()`. Components join records by explicit IDs and omit ORM relationship mappings. Shared write functions enforce expected revisions atomically. Database constraints enforce uniqueness under concurrent writes.
- **Transactions** belong to the business operation. Participating components share a scoped EF Core context through their contracts. Use serializable isolation for decisions spanning multiple rows. Retry serialization failures with fresh reads and a fresh context, for up to three total attempts before returning `503`. [Write protocol](specs/implementation-handoff.md#3-shared-write-protocol) Document changes, history, the request-ID receipt, and any outbox entry commit together. External calls run after that commit.
- **Error handling** translates failures into REST Problem Details. Include only validation details authorized for the caller, distinguish authorization failures from revision conflicts, and attach a trace ID for operator diagnostics. Failed migration applies use the same disclosure rules as preview. [Migration preview access](specs/access.md#migration-preview-access)

### Database schema changes

Use **EF Core code-first migrations** for the PostgreSQL schema. Each owning component describes its tables, keys, indexes, and concurrency tokens in `IEntityTypeConfiguration<TEntity>` classes under `Data/Mappings/`. The shared persistence context discovers these mappings with `ApplyConfigurationsFromAssembly`. Business-to-contract mapping stays in `Business/`.

Starting with the first persisted entity, generate migrations from the model with `dotnet ef migrations add <Name> --project OpenKern --output-dir CrossCutting/Persistence/Migrations`. Commit the generated migration and model snapshot together. Apply them with `dotnet ef database update --project OpenKern`. Express every schema change through EF migration operations and let the provider generate the SQL.

During pre-live development, if existing data is incompatible with a schema change, the developer can drop the affected development database and recreate it by applying the migrations from scratch. Workspace definition changes still follow the proposal and review process in DefinitionMigrations.

## How owners collaborate

**Close an issue**

1. The controller calls Documents. Workflows resolves *Close*. Authorization checks the right to transition and, if Resolution was supplied, the right to edit that field. DocumentValidation checks the proposed values.
2. For an external check, TransitionAttempts stores the proposed changes and CheckDelivery queues the request in one commit. The issue remains in *In Progress*. The assigned receiver can fetch permitted proposed values using the check ID and its own identity.
3. On final acceptance, Authorization rechecks the original submitter’s transition and field-edit rights. Loss of a required right cancels the attempt. Otherwise Documents writes Resolution and *Done*, DocumentHistory appends one revision, TransitionAttempts completes the attempt, and NotificationDelivery queues the event in the same commit. Decline, cancellation, or timeout discards the staged edits and releases the lock. Late replies cannot revive the attempt.

**Replace a workflow state.** DefinitionProposals previews the affected active issues. On apply, DefinitionMigrations rechecks validity and destination bindings, then calls Documents for state mappings, TransitionAttempts and CheckDelivery for obsolete checks, and RoleAssignments for any revocations. Configuration activates the version and WorkspaceHistory records the migration atomically. Remaining proposals are revalidated. Archived issues use the new rules on restore.

**Purge a retired field.** RetiredFieldPurges confirms retirement through Configuration. In the purge transaction, Documents erases current values, DocumentArchives erases archived copies, DocumentHistory erases historical values, and TransitionAttempts clears staged copies. WorkspaceHistory records the field ID, actors, and time of the purge.
