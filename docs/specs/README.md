# Headless behavior specifications

Start with the two shipped JSON definitions and their schema. The contributor walkthrough covers local validation and the headless milestone test from first import to explicit activation on a single build. The other scenarios use those applications or describe their own fixtures. [Contributor walkthrough](workspaces.md#from-a-checkout-to-two-live-workspaces) · [Product requirements](../requirements.md) · [Architecture](../architecture.md)

Across capabilities, rejected REST requests return Problem Details with a trace ID. Validation errors identify fields and reasons only when those details are visible to the caller. A stale revision is distinguishable from a permission denial. [Migration preview access](access.md#migration-preview-access)

For the optional frontend, follow Lukas from a shared board through workspace setup, permission previews, and publishing a translated workflow label. [Frontend interaction specification](frontend.md) · [Interactive mockup](../design/frontend-reference.html)

For the document workspace, use the requirements for finding, creating, editing, linking, moving, archiving, and restoring a record. The specification maps the interactive reference to host contracts and live browser acceptance cases. [Document workspace specification](document-workspace.md) · [Interactive document workspace](../design/configuration-studio.html)

For workspace definition authoring, use the Configuration Studio requirements and acceptance scenarios. They cover the editable settings, per-element icon and color controls, workflow connections, and the path from a draft to activation. [Configuration Studio specification](configuration-studio.md)

| Capability | What to verify | Executable scenarios |
| --- | --- | --- |
| [Workspaces and definition changes](workspaces.md) | Provision both applications, preview under live permissions, and apply or roll back a migration as one operation. | [Imports and rollback](../../OpenKern.Tests/WorkspaceApiTests.cs) · [Preview disclosure](../../OpenKern.Tests/MigrationAccessTests.cs) · [Concurrent proposals](../../OpenKern.Tests/MigrationApplyTests.cs) · [Startup and export](../../OpenKern.Tests/StartupProvisioningTests.cs) |
| [Identity and access](access.md) | Combine grants and state restrictions, separate role management from assignment, preserve the last verified human, and audit recovery. | [Document permissions](../../OpenKern.Tests/DocumentPolicyTests.cs) · [Assignments](../../OpenKern.Tests/RoleAdministrationTests.cs) · [Administrator handover](../../OpenKern.Tests/MigrationAdminTests.cs) · [Installation recovery](../../OpenKern.Tests/AdminRecoveryTests.cs) |
| [Documents and relationships](documents.md) | Validate a save without disclosing hidden inputs, preserve issued numbers, enforce uniqueness under contention, replay writes, and edit a link from either side. | [Writes and retries](../../OpenKern.Tests/DocumentApiTests.cs) · [Numbering and validation](../../OpenKern.Tests/DocumentWriteBoundaryTests.cs) · [Compound uniqueness](../../OpenKern.Tests/InventoryDocumentTests.cs) · [Multiple links](../../OpenKern.Tests/MultipleReferenceTests.cs) |
| [Workflows and delivery](workflows.md) | Close through external checks, handle decline and cancellation, deliver committed revisions in order, and reconcile stock externally. | [Checked transitions](../../OpenKern.Tests/IssueWorkflowTests.cs) · [Multiple receivers](../../OpenKern.Tests/MultipleCheckTests.cs) · [Notification ordering](../../OpenKern.Tests/NotificationOrderingTests.cs) · [Retry and skip](../../OpenKern.Tests/DeliveryOperationsTests.cs) · [Inventory reconciliation](../../OpenKern.Tests/InventoryReconciliationTests.cs) |
| [History, archive, and erasure](history.md) | Read an exact revision under current rights, restore an archive, erase stored values, and enforce current permissions when replaying an erasure receipt. | [Restore across a migration](../../OpenKern.Tests/ArchiveRestoreTests.cs) · [Retired field access](../../OpenKern.Tests/RetiredFieldVisibilityAdministrationTests.cs) · [Purge](../../OpenKern.Tests/FieldPurgeTests.cs) · [Archived deletion](../../OpenKern.Tests/ArchivedRecordErasureTests.cs) · [Receipts after deletion](../../OpenKern.Tests/ErasureReceiptStateTests.cs) |
| [Views, search, and export](queries.md) | Apply current access before filtering, sorting, counting, returning search excerpts, and emitting each CSV row. | [Views and reference visibility](../../OpenKern.Tests/SharedViewTests.cs) · [Document-state restrictions](../../OpenKern.Tests/DocumentPolicyTests.cs) · [Search and live exports](../../OpenKern.Tests/SearchAndExportTests.cs) |

## End-to-end acceptance

Run both shipped applications from a fresh checkout using the PostgreSQL release walkthrough. [Headless release](headless-release.md)

- **Issue tracker.** Create an issue, start it, and close it with a proposed Resolution. Exercise acceptance and cancellation on separate attempts. Fetch the notified revision after a later edit. With other issues in *In Review*, preview and apply a state replacement. [Transition scenarios](workflows.md#closing-an-issue) · [Revision reads](history.md#reading-a-revision) · [Migration scenario](workspaces.md#replacing-a-state-in-a-live-workspace)
- **Inventory.** Define Stock without a workflow and make Warehouse plus Product unique. Approve a separate Stocktake, then let the inventory service reconcile the stock record under its own identity. Exercise a stale write and a successful retry. [Concurrent writes](documents.md#concurrent-writes-and-retries) · [Stocktake scenario](workflows.md#reconciling-a-stocktake)

## Accepted implementation handoff

Start with definition validation, then deliver the authenticated stage, inspect, activate, and readback flow against PostgreSQL. The handoff specifies the REST responses and write protocol. Its acceptance gates cover rollback, concurrent writes, and replay. [First implementation handoff](implementation-handoff.md)

The accepted policies count verified human administrators using observed identity evidence, retain actor-scoped write receipts for the workspace lifetime, and recheck the original submitter’s rights at final acceptance. [Product decisions and acceptance cases](implementation-handoff.md#4-accepted-product-decisions)
