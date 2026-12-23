# Workspaces and definition changes

**Owners.** Workspaces creates workspace identity. StartupProvisioning tracks processed startup input. DefinitionExchange owns JSON and its published schema. Configuration owns definition versions. DefinitionProposals owns proposal review and mappings. DefinitionMigrations coordinates activation. [Architecture](../architecture.md#workspaces-and-definitions)

## From a checkout to two live workspaces

Start with the [issue tracker](../../examples/issue-tracker.json), [inventory](../../examples/inventory.json), and their [workspace definition schema](../../OpenKern/wwwroot/schemas/workspace-definition.schema.json). In each file, object keys identify types, fields, roles, states, and transactions. Labels are display text. For example, `stock.unique` names the two fields that identify a stock record, and the issue’s `close` transition names the field and external check required before closing.

With the [selected .NET SDK](../../global.json), run the API from the repository root. Open `http://localhost:5092/schemas/workspace-definition.schema.json` to read the schema served by the host.

```sh
dotnet run --project OpenKern --launch-profile http
```

Both files can also be checked offline with a JSON Schema 2020-12 validator. For example, with `check-jsonschema` installed:

```sh
check-jsonschema --schemafile OpenKern/wwwroot/schemas/workspace-definition.schema.json examples/issue-tracker.json examples/inventory.json
```

The schema describes the portable structure used by these examples. Import must also resolve names within a definition, such as the stock reference target and the issue’s starting state. Activation must verify environment bindings. Passing a schema check alone establishes neither of those outcomes.

**Live acceptance tests.** Initial import, proposal inspection, activation, document writes, and the state replacement below run against PostgreSQL. The migration tests also exercise partially visible diagnostics, a failed commit, concurrent applies, and pending checks. [Run the initial import](../api-walkthrough.md#import-through-the-api) · [Run the active migration](../api-walkthrough.md#migrate-the-review-state-in-a-live-workspace)

During initial import the creator can inspect, correct and activate the proposal while holding the installation’s creation permission. If the preview reports a missing destination, configure the binding and inspect the same proposal again. If it reports a missing bootstrap Admin claim mapping, PUT the complete corrected definition to the same proposal URL with the quoted revision in `If-Match` and inspect it again. The workspace and proposal IDs stay the same. [Bootstrap authority](implementation-handoff.md#2-deliver-one-rest-flow)

1. **Prepare the environment.** Configure the installation’s OIDC provider and workspace-creation permission. For this exercise, give Lukas the sample admin and business-user claims in each workspace (`issue-admins` and `issue-editors`, `inventory-admins` and `inventory-counters`). Bind the named destinations `issue-review`, `issue-reporting`, and `inventory-service` in their respective environments before activation. Keep endpoint credentials local.
2. **Import and exercise both definitions.** For each file, follow the accepted REST flow: create the workspace and stage its initial proposal, inspect readiness, explicitly apply it, and read back active version 1. [REST contract](implementation-handoff.md#2-deliver-one-rest-flow) Check that Issues exposes the Issue type and Inventory exposes Warehouse, Product, Stock, and Stocktake. Record the active definition versions. Create an issue, run *Start* and *Request review*, and record its ID. Create a warehouse, a product, and a stock record referencing both with quantity 12. Retrieve the two documents under their respective workspace permissions.
3. **Stage an actual change.** Copy the issue definition. In `issue.workflow`, replace the state key `inReview` with `awaitingApproval`, label it *Awaiting Approval*, and update the `review.to` and `resume.from` references. Update the same state in `issue.fields.resolution.editStates`. Import the copy into the existing Issues workspace. Preview identifies the readable issue still in *In Review*. Supply the bulk state mapping and preview again.
4. **Apply and verify.** Explicitly apply the valid proposal. Read the same issue ID in *Awaiting Approval* and verify that its earlier history is available. Read Inventory again. Its active version and stock quantity must match step 2. These observations, from the same build, establish that changing an application required only a definition and a mapping.
5. **Trace the operation.** Follow the import from DefinitionExchange to Workspaces and Configuration. For the update, locate proposal staging in DefinitionProposals, document evaluation in DocumentValidation, disclosure decisions in Authorization, and activation in DefinitionMigrations. A contributor should be able to identify which owner explains a rejected preview or a failed activation using this trace and the [component map](../architecture.md#component-ownership).

For an active workspace, `GET /api/workspaces/{w}/proposals` lists pending proposal IDs and base versions under the caller’s definition-read permission. A preview includes `activeVersion`, `revision` and `canApply`. Send the quoted revision in `If-Match` for every replacement, mapping or backfill change, and activation, including the first activation. A missing header returns `428 proposal_revision_required`. A stale revision returns `412 proposal_changed`. Reopen the preview to continue.

Save any mapping changes with PUT to the proposal’s `/mappings` endpoint. After correcting a proposal, use that endpoint to confirm or clear previous mappings. Review the saved proposal and POST `{}` to `/apply` with its new revision. Activation uses only the saved mappings. Supplying different mappings or trying to confirm previous choices during activation returns `409 mappings_not_reviewed`. The activation transaction rechecks permissions, bindings, records and readiness.

## Preview without saving

For changes that preserve permissions, send a complete candidate definition to `POST /api/workspaces/{w}/proposals/preview?baseVersion=N`. This evaluates the active records without saving a proposal. It returns readiness, missing destinations, retiring fields, definition issues, the number of visible diagnostics and up to 25 of those diagnostics under [live permissions](access.md#migration-preview-access).

To stage the candidate for human review, send the same body to `POST /api/workspaces/{w}/proposals/strict?baseVersion=N`. Both routes require `readDefinition` and `editDefinition`. They reject changes to roles, claim mappings or access restrictions even for administrators. A stale base returns `409 definition_changed`. Staging creates a new proposal and can succeed with unresolved migration blockers. Review the saved proposal before applying it. [MCP example](../mcp.md#c-preview-a-configuration-change) · [REST tests](../../OpenKern.Tests/StrictProposalTests.cs)

## Provision and stage

For installation-managed provisioning, apply the PostgreSQL migrations and configure a stable workspace UUID in `StartupProvisioning:Workspaces:{workspaceId}:DefinitionFile`. Use an absolute JSON file path or one relative to the host’s content root. Configure the workspace’s destination bindings before its first boot. An issue-tracker deployment can use the following host configuration with the example file mounted at the indicated path.

```json
{
  "StartupProvisioning": {
    "Workspaces": {
      "8911c0ad-d5dd-4623-ba75-6d3f9e2d9309": { "DefinitionFile": "/etc/openkern/issue-tracker.json" }
    }
  },
  "Destinations": {
    "8911c0ad-d5dd-4623-ba75-6d3f9e2d9309": {
      "issue-review": { "Endpoint": "https://review.example.org/check" },
      "issue-reporting": { "Endpoint": "https://report.example.org/events" }
    }
  }
}
```

On first startup, the host validates the definition and its admin mapping and activates version 1 in one transaction. A failure rolls back workspace creation. A later start with the same JSON preserves local edits. Changed input stages a complete proposal based on the current version. The active version changes when an authorized caller reviews and applies it. The workspace history records the originating installation actor and proposal ID.

With `readDefinition`, GET `/api/workspaces/{workspaceId}/startup` for the most recently processed proposal ID, then GET `/api/workspaces/{workspaceId}/proposals/{proposalId}` to inspect it. GET `/api/workspaces/{workspaceId}/definition/export` for raw JSON that can be imported or provisioned in another workspace. Bind named destinations to endpoints and credentials in each environment. [PostgreSQL startup and export tests](../../OpenKern.Tests/StartupProvisioningTests.cs)

| Given | When | Expected result |
| --- | --- | --- |
| An installation permits Lukas to create workspaces. | He imports valid issue-tracker and inventory definitions into separate workspaces. | Both run on the same kernel with independent document types, roles, and data. Export yields a definition that can be reviewed against the published JSON schema. |
| Startup creates a workspace with its configured Admin mapping. An editor later relabels a field in the workspace. | The host restarts with the original input, then later starts with changed input. | The first restart preserves the edit. The changed input produces a proposal for review. The active definition continues serving requests. |
| A proposed workflow references a named destination missing from the target environment. | An editor imports and reviews the proposal, then an authorized caller tries to apply it. | Review identifies the missing binding. Activation requires the binding. Export includes the destination name and omits credentials and environment-specific endpoint bindings. |
| Two proposals share a base version. One relabels Title. The other adds Flagged. | The first is applied and the second is reviewed again. | The second can retain both changes. If both proposals instead give Title different labels, the second stays pending for resolution. An unversioned import takes the live version at import time as its base. |

Proposals can introduce independently named views, grants for different document types on a role, and state restrictions for different actions. Changes to OIDC mappings are compared by claim name and value. Two proposals can assign different groups independently or give the same group the same roles. When two proposals give one group different roles, inspect the conflict and submit the intended mapping against the active version.

## Saving workspace colors and icons

The optional `appearance` section belongs to the versioned definition. Choose a six-digit hex color, an icon, or both. The icon choices are `circle`, `diamond`, `flag`, `star`, `check`, `square`, and `triangle`. Omit a property to use its default and remove the element entry to reset both choices.

```json
{
  "appearance": {
    "workspace": { "color": "#19332e", "icon": "square" },
    "documentTypes": { "issue": { "icon": "flag" } },
    "states": { "issue": { "inProgress": { "color": "#2a6494", "icon": "circle" } } },
    "navigation": { "openIssues": { "icon": "diamond" } },
    "layouts": { "board": { "icon": "square" } },
    "badges": { "pending": { "color": "#77500b" } }
  }
}
```

Type and state keys reference the definition. Navigation uses stable view or navigation item IDs. Layouts accept board and table, and badges accept pending, ready, and flagged. Use `people` keyed by subject for avatars and `records` keyed by canonical document UUID for markers such as a Project’s color. Text labels and translations are independent of these overrides.

A definition editor stages overrides in a proposal. Inspect the candidate to preview, then explicitly apply it to publish. Export retains the complete catalog. Normal shared-view reads include `appearance` when configured. They expose the current workspace, type and view styles, represented states, global badges and layouts, and relevant people and readable record markers. A board reader does not need permission to export the definition. [Issue tracker example](../../examples/issue-tracker.json) · [Reusable conditions and grants](access.md#reuse-a-condition-for-reads-edits-and-close)

## Reading translated labels

The issue tracker example declares English as its default language and supplies a partial German catalog. Under `translations.de.documentTypes.issue`, the transition ID `close` maps to **Schließen**. The state `inReview` has no German entry and displays its source label **In Review**. A definition can omit both `defaultLanguage` and `translations`, as the inventory example does.

- Stage label changes in a normal definition proposal and apply it. Omit a translated entry to restore fallback. The export keeps every catalog and the original labels.
- With `readDefinition`, GET `/api/workspaces/{workspaceId}/definition/labels?language=de-CH` for the active version and its resolved workspace, view, role, and document-type labels. Within each document type, `fields`, `states`, and `transitions` are keyed by stable IDs. Roles use their ID as the source label.
- A board client can GET `/api/workspaces/{workspaceId}/views/run?viewId=openIssues&language=de` under its existing view permissions. The optional `labels` object names the view and document type. It includes fields and states represented on the returned page and granted transitions whose source state occurs on a returned active record. Submitting a transition still checks current authorization, validation, and pending work.

Lookup is case-insensitive and applies separately to each label. For `de-CH` it tries `de-CH`, then `de`, then the workspace default language and its parents, then the source label. The labels endpoint uses the workspace default when the language query is omitted. Shared-view responses include labels when the client supplies the query. To run **Schließen**, the client submits `close`.

### Review a translation suggestion for Close

Lukas opens **Issue → Workflow → Close → Translations**. The editor reads `GET /api/workspaces/{workspaceId}/definition/labels/suggestions` with his `editDefinition` permission. The response names the installation’s provider. A null `provider` leaves manual entry available. [Installation settings](run-headless.md#optional-translation-service)

1. Lukas asks for a German suggestion. The editor POSTs the following JSON to the same endpoint. Each entry in the path is a literal key in the resolved label catalog, so IDs containing punctuation work too.

   ```json
   { "labelPath": ["documentTypes", "issue", "transitions", "close"], "targetLanguage": "de" }
   ```

2. OpenKern reads **Close** from the active definition in the workspace’s default language. Include an optional `proposalId` to resolve the path against that pending proposal. The caller needs editing access and permission to inspect the proposal. For a first proposal the response uses `baseVersion: 0` until version 1 exists. It sends the label and language information when Lukas requests the suggestion. A workspace without a default language uses provider language detection. The response includes the base version for the editor’s proposal. A provider might return the following wording.

   ```json
   { "baseVersion": 1, "provider": "LibreTranslate", "sourceLanguage": "en", "source": "Close", "targetLanguage": "de", "suggestion": "Schließen" }
   ```

3. Lukas can discard the suggestion, use **Schließen**, or edit it to **Vorgang schließen**. To save his review, the editor sets `translations.de.documentTypes.issue.transitions.close` on the definition from that base version and stages it with `POST /api/workspaces/{workspaceId}/proposals?baseVersion=1`. The board continues to show the published label.
4. A caller with `applyMigration` reviews and applies the proposal through the usual endpoints. The next German board read shows the reviewed wording. If the provider is offline, Lukas can enter a label and follow the same publishing steps.

## Fill missing values when a field becomes required

In **Fields**, add a field to an existing type or select **Require a value on save** for an optional field. Save the proposal and open **Review changes**. **Blocking fields** lists the visible fields that failed validation and their affected record counts. Use **Edit backfill** on a field to select it in the editor below.

- Choose **Fixed value** to supply one value for the field. Dates use a date input, quantities a number input, and references a record picker. An assignee backed by a workspace subject directory uses the same person picker as the document editor and saves the selected subject ID.
- Choose **Copy from another field** to take the value from each record’s own source field. For example, add **Due date**, remove the old **Scheduled** date from the draft, and update any rules or views that refer to Scheduled. Save the proposal, select Due date, and choose Scheduled as the source. The source picker uses the live definition, so Scheduled is available throughout review. Source and destination must belong to the same type and have the same field type. Reference fields also need the same target type and cardinality.

Select **Preview backfill** to save the rule and see each visible record’s proposed value. Copy rules read the original record before any changes in the proposal. A missing source leaves an optional destination empty and blocks a required destination. The reviewer must be able to read both fields and the record to see a copied value or a diagnostic that depends on it.

Activation rechecks live data. It fills only missing destinations, including on records created after preview, and uses the latest source values. Blank text and empty reference lists count as missing. Zero and false are valid values. Archived records are checked on restore. The host checks reference targets, comparisons, and uniqueness against the projected data. A pending transition on an affected record must finish or be cancelled before the backfill can proceed.

The applier needs migration permission, current access to the source values, and permission to read and edit the affected records and destination fields. Several field changes and a workflow-state mapping on the same record produce one migration revision. A failed activation rolls back the definition, record edits, uniqueness reservations and history together.

If you can preview the copied values but lack edit access, the review identifies the affected fields where your permissions allow that detail. An authorized operator can open the same saved proposal. If the live roles lack the necessary edit grant, a role administrator can activate a separate role change first. Reopen the original proposal to review it against the new live version before activating.

For ongoing data stewardship, assign the workspace’s **Data administrator** preset in that separate proposal. The operator can inspect the same fields in the record editor, repair individual values, and apply the saved backfill. [Assign a data administrator](access.md#assign-a-data-administrator)

For API clients, PUT a rule to `/api/workspaces/{w}/proposals/{p}/backfills` with the reviewed revision in `If-Match`. Use `{"typeId":"issue","fieldId":"due","sourceFieldId":"scheduled"}` for a copy or `{"typeId":"issue","fieldId":"assignee","value":"triage"}` for a fixed value. Send `"value":null` without a source to remove the rule. GET the proposal again for the saved rules, new revision, readiness, and permission-filtered `field_backfilled` diagnostics with each record’s `proposedValue`. POST `{}` to the apply endpoint with the new revision. Replacing the proposed definition clears its saved backfills.

Choose fixed values with care. A literal can remain in an applied proposal after the destination field is retired and its document values are purged. [Purge scope and retained configuration](history.md#retirement-and-erasure)

## Adding a first workflow

When a type already has active records, preview reports `state_mapping_required` for each readable record without a state. For example, if Stock gains a workflow starting in `available`, PUT `{"mappings":[{"typeId":"stock","from":null,"to":"available"}]}` to the proposal’s `/mappings` endpoint with the quoted revision in `If-Match`. In the browser, select **Stock**, set the **Unassigned** mapping and confirm it.

An explicit JSON null source is valid only for a live type without a workflow and only when the target is its proposed initial state. Omitting `from`, using an empty string, or mapping the same source twice fails validation. Inspect the proposal again before applying. Each mapped active record keeps its ID and receives a migration revision from null to the new state. Archives keep their unassigned state until a user restores them into a current state.

## Replacing a state in a live workspace

1. **Set up.** An active issue and an archived issue are both *In Review*. A different issue has a pending transaction whose destination is *In Review*. Stage a definition replacing that state with *Awaiting Approval*.
2. **Review.** Validate every active document and project the results through the reviewer's [current access](access.md#migration-preview-access). A reviewer can bulk-map *In Review* to *Awaiting Approval* even though the live workflow has no transition between them. While the proposal is pending, callers can still create, edit, and transition documents under the live definition.
3. **Recheck.** After review, create an active issue that violates a new required-field rule. Apply must report that the proposal is blocked and preserve the live version and all documents. Apply errors follow the same disclosure rules as preview. Have an authorized editor correct the issue and apply with migration permission.
4. **Observe the commit.** The new definition and mappings become visible together. The mapped issue retains its ID and history. The obsolete pending attempt is cancelled and its queued checks are discarded. The archived issue retains its original state until restore. Workspace history identifies the migration, and outstanding proposals are revalidated.

Preview and activation check whether a proposed `actionStates` restriction would newly deny access to an archive whose captured state is absent from the proposed workflow. The proposal stays blocked, and reviewers see `archive_state_restricted` only for archives they can read. Include the captured ID in [historical state permissions](access.md#keep-archived-states-available-to-permissions). For an archive that predates the workflow, keep the affected action unrestricted by state or restore the record before introducing the restriction.

When a workflow state is removed, preview also flags lost references to that state in role `readWhen` grants and field `readStates` lists. These `archive_read_changed` warnings apply to readable archives and visible fields. Reviewers can proceed if the permission change is deliberate.

When an applied proposal omits a field ID, retire it and preserve its access policy and stored history. When it removes an assigned role, preview affected people and clients, enforce last-admin protection, and audit assignment revocations in the same commit. An actor with assignment rights may grant a replacement role before apply. [Access](access.md) · [Retirement and erasure](history.md#retirement-and-erasure)

The current release supports state mappings, field retirement, required-field and uniqueness changes, and changes to roles and their claim mappings. State mappings affect active records. An archived issue retains its captured state until an authorized restore revalidates it. A retired field retains its historical read policy until an authorized policy change or purge. Its ID stays reserved within the document type. Removing a document type remains blocked. Changing a stable field's type or reference target requires a new field ID. [Archive and restore walkthrough](../api-walkthrough.md#archive-and-restore-an-issue-through-a-state-rename) · [Field retirement and purge walkthrough](../api-walkthrough.md#retire-and-purge-issue-resolution)
