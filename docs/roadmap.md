# OpenKern delivery roadmap

The headless release is complete. The shipped issue tracker and inventory run on the same kernel build and PostgreSQL database before and after a host restart. [Release walkthrough](specs/headless-release.md) · [Product requirements](requirements.md) · [Component ownership](architecture.md#component-ownership)

## Delivered

Commit `80c71ab` implements milestones 3–12. The first release, `eec2ff0`, passed 114 tests. The specification audit brought build `39d1e9f` to 132. Security release `ad4abd2` passed all 145 Release tests from a clean checkout with zero build warnings and zero skips on PostgreSQL 18.6. [Specifications and executable scenarios](specs/README.md) · [Recovery and security checks](specs/headless-release.md#recovery-and-security-checks)

| Capability | Working evidence |
| --- | --- |
| Workspace definitions | Both examples pass the published schema and can be imported, previewed, activated, and read back after restart. [Import walkthrough](api-walkthrough.md#import-through-the-api) |
| Documents and workflows | Revision checks, actor-scoped retries, uniqueness, history, checked transitions, and ordered notifications run through the API. [Document writes](api-walkthrough.md#create-edit-and-close-an-issue) · [Delivery ordering test](../OpenKern.Tests/NotificationOrderingTests.cs) |
| Active migrations and archives | A review-state replacement respects live permissions during preview. Active issues move on apply. Archived issues retain their captured state until an authorized restore. [Migration](api-walkthrough.md#migrate-the-review-state-in-a-live-workspace) · [Restore](api-walkthrough.md#archive-and-restore-an-issue-through-a-state-rename) |
| Erasure and retained links | Field retirement and purge, single-record redaction, and archived deletion preserve the required audit evidence. An authorized reader can see the deleted project’s ID on its issue. [Field purge](api-walkthrough.md#retire-and-purge-issue-resolution) · [Archived deletion](api-walkthrough.md#redact-an-archived-issue-and-delete-its-project) |
| Project-to-issue navigation (`a7b4505`) | A project lists the caller’s visible active issues. Moving one updates its reference and records one edit across retries. The same API lists and moves stock by warehouse. [Walkthrough](api-walkthrough.md#open-a-project-and-move-an-issue) · [PostgreSQL tests](../OpenKern.Tests/IncomingRelationshipTests.cs) |
| Shared saved views (`1406c08`) | The issue tracker and Inventory ship views. Each page and its total reflect current document and field access. A view survives restart and can include authorized archives. [Walkthrough](api-walkthrough.md#run-a-shared-saved-view) · [PostgreSQL tests](../OpenKern.Tests/SharedViewTests.cs) |

The eight frontend milestones are delivered in the working tree. The Rider walkthrough covers shared views and workspace configuration with the same authenticated API as the headless examples. [Frontend milestones and acceptance results](#optional-ui)

## Completed headless milestones

| Step | Delivered and verified |
| --- | --- |
| 3. Document and workflow-state permissions | Two assignees see different issues. A reassignment changes the next view, document read, and incoming-link list. Current state and field access govern history, counts, closed-state edits, and pending transitions. [Permission tests](../OpenKern.Tests/DocumentPolicyTests.cs) |
| 4. Search and number lookup | Search uses configured, readable fields for matches and excerpts. The original issue number resolves after a prefix change under current read permissions. [Search tests](../OpenKern.Tests/SearchAndExportTests.cs) |
| 5. Stream a view as CSV | Export requires its own permission. A stream spans multiple pages and omits a row when the reader loses access before it is emitted. [Export tests](../OpenKern.Tests/SearchAndExportTests.cs) |
| 6. Multiple links and eligibility | A document can link to several targets. The kernel enforces eligibility for new links, preserves existing links across state changes, and applies current disclosure rules in both directions. [Reference tests](../OpenKern.Tests/MultipleReferenceTests.cs) |
| 7. Compare fields on a document | A definition can require End to follow Start. Invalid edits leave the revision alone. Migration preview applies the same rule and protects hidden dates. [Validation tests](../OpenKern.Tests/FieldComparisonTests.cs) |
| 8. Reconcile inventory externally | A receiver reads an approved count of 10 at its exact revision, handles a concurrent edit, and updates Stock with a safely replayable request. The inventory calculation lives in the receiver. [Reconciliation test](../OpenKern.Tests/InventoryReconciliationTests.cs) |
| 9. Assign workspace roles | Assignments to people and service accounts take effect on the next request in that workspace. Role removal is reviewed and audited. Concurrent revocations preserve the last verified human administrator. [Role tests](../OpenKern.Tests/RoleAdministrationTests.cs) |
| 10. Recover workspace administration | An authorized installation operator repairs an administrator mapping after an external identity change. Recovery records the operator and restores administrative access while preserving business-data permissions. [Recovery test](../OpenKern.Tests/AdminRecoveryTests.cs) |
| 11. Operate webhook delivery | Binding, retry, and skip have separate rights. Rebinding invalidates the old checker’s access and in-flight approval. A skip records the operator and reason, then releases the next queued notification. [Delivery tests](../OpenKern.Tests/DeliveryOperationsTests.cs) |
| 12. Provision and export | Startup activates a valid definition atomically. Restart preserves local edits, while changed input stages a proposal. An exported definition can be imported with another installation’s bindings. [Provisioning tests](../OpenKern.Tests/StartupProvisioningTests.cs) |

## Headless release acceptance

- [x] Import, preview, and activate both shipped definitions on one build. Restart against the same database, navigate a project, find the assignee’s issues, close one through its external check, inspect its history, and reconcile a stocktake through the inventory service. [Two-application test](../OpenKern.Tests/HeadlessReleaseTests.cs)
- [x] Publish the host with both examples, matching schema, and deployment instructions. Run the standalone SQL on a fresh database and upgrade a database initialized with the previous release’s 11 migrations. Reapply the script and verify all 12 migrations and the original write receipt. Run the extracted release, fetch the schema, and verify that an unauthenticated view request receives HTTP 401. [SQL regression test](../OpenKern.Tests/ReleaseMigrationScriptTests.cs) · [Deployment guide](specs/run-headless.md)
- [x] Upgrade the specification-audited release from 12 to 13 migrations. Confirm that two existing workspaces each receive a distinct 32-byte key for webhook approvals and that both keys survive reapplication of the shipped SQL.
- [x] Recover the committed issue, audit trail, request receipt and pending notification on a second PostgreSQL server while the source continues to accept edits beyond the backup snapshot. [Logical backup drill](specs/database-restore-drill.md)
- [x] Fence a PostgreSQL primary during authenticated API writes, check its synchronous standby before promotion, retry interrupted requests, and deliver its pending webhooks. [Failover drill](specs/postgres-failover.md)
- [x] Recover a physical base backup to a named WAL position. Compare documents, audit, receipts and queued work with the recorded cut, then verify the exclusion of later writes, access grants and acknowledgments. [Point-in-time recovery](specs/point-in-time-recovery.md) · [Pending workflow checks](../OpenKern.Tests/PendingCheckRecoveryTests.cs)
- [x] Exercise OIDC discovery against a real Keycloak realm over HTTPS. Rotate signing keys during authenticated requests, then compare running and freshly started verifiers after retirement. [Rotation exercise and observations](specs/oidc-rotation.md)

The Release suite passed all 149 tests on PostgreSQL 18.6 with zero skips after the four physical recovery cases were added. [Recovery commands and scope](specs/headless-release.md#recovery-and-security-checks)

## Optional UI

**Working today.** In **Project management**, an assignee can open **My open issues**, switch between Board and Table, and open the same permission-filtered issue detail from either. **Fix invoice rounding** already has a pending Close. The detail shows the committed state, requested move and readable proposed fields, and refreshes while the check is pending. The BlazorBlueprint theme picker saves personal browser preferences. [Issue detail acceptance test](../OpenKern.Tests/IssueDetailRenderingTests.cs)

As `editor`, [request Close and see approval or decline](browser-walkthrough.md#follow-a-pending-check), [approve a stocktake in Inventory](browser-walkthrough.md#approve-a-stocktake) or [book equipment in Workshop reservations](browser-walkthrough.md#book-equipment).

**Authentication across UI milestones.** Each new feature route inherits the sign-in requirement and uses the scoped bearer client. The host checks workspace and document permissions on every request. The API coverage test inspects every mapped business route, including routes added in later milestones. [Session behavior](frontend-architecture.md#sign-in-and-session-changes) · [Authentication coverage](specs/access.md#where-authentication-applies)

### First delivery — working in shared views

- [x] **1. Request Close from issue detail.** The form uses the permitted inputs and editable fields for that issue. A caller with a blank read-only Resolution sees whom to ask. Writes carry an expected revision and retries reuse the same idempotency key.

  **Verified** in the Rider walkthrough with an approval, a decline with a reason, and the original read-only assignee. [Browser walkthrough](browser-walkthrough.md) · [Close request tests](../OpenKern.Tests/RequestCloseTests.cs)

- [x] **2. Move a card through its workflow.** Drag a card onto a permitted lane or use its **Move…** link with the keyboard. Both open the existing transition form. The editor chooses an action when several lead to the same lane.

  **Verified** with an immediate move, two paths to Done, an approval, and a decline. The board updates counts from the saved view, keeps pending cards in their source lane, and reloads the record and available actions after a stale write. Reassignment removes an issue Lukas can no longer read. [Browser walkthrough](browser-walkthrough.md) · [Move choices by role](../OpenKern.Tests/BoardRenderingTests.cs) · [Pending and settled board results](../OpenKern.Tests/RequestCloseTests.cs)

- [x] **3. Finish the shared and private view walkthroughs.** Each demo account can switch from **My open issues** to **Inventory → Stock → Stock on hand** and see 54 stock records across two pages, with readable warehouse and product names. **Save private view** saves the preferred layout and sort direction for this workspace and browser. The server applies the sort to authorized rows before pagination and keeps the published filters.

  **Verified** with **Low stock first** across reload, edit and deletion. In the current demo, sign out and reopen Stock as another account in the same browser. Only that account’s private presets should be visible. [Browser walkthrough](browser-walkthrough.md) · [Numeric sorting and permissions](../OpenKern.Tests/SharedViewTests.cs) · [Private view isolation](../OpenKern.Tests/PrivateViewTests.cs)

### Configuration delivery — from a blank workspace to a published change

- [x] **4. Create and correct the first draft.** An authorized creator starts **Support desk** with zero types, adds Issue and Project with stable IDs and number prefixes, configures a role and builds a shared view with columns, sort, a filter and card fields. Local edits survive reload in the same tab. Staging opens the saved first proposal.

  **Verified** with a missing administrator mapping. Lukas adds the mapping and saves corrections under the same workspace and proposal IDs. Reopening the link shows **Ready for activation**. Another account cannot open the pending proposal. [Walkthrough](browser-walkthrough.md) · [Bootstrap authorization tests](../OpenKern.Tests/WorkspaceApiTests.cs)

- [x] **5. Configure fields, relationships and workflows.** Workspace administrators can configure references, required values, comparisons, uniqueness, eligible target states and deletion behavior. Each type owns its fields, states, transitions, required inputs and delivery destinations.

  **Verified** by changing End date from *after* to *on or after* Start date and observing equal dates pass. A blank workspace contained an Issue with conditional Resolution and a Project that required Project lead on Launch. An Issue’s Customer portal link opened its Project and three readable incoming issues. [Rule examples](specs/frontend.md#editing-validation-rules) · [Browser walkthrough](browser-walkthrough.md)

- [x] **6. Author reusable conditions and permissions.** The condition library shows each expression and its uses. The permission editor compares roles across workspace actions, document actions, transitions, and field Read and Edit. Policy changes and claim assignments use their respective permissions.

  **Verified** from a blank Issue. Lukas reused *Caller is the assignee* for reading, editing Resolution and running Close. The sample allowed a blank Resolution with Flagged absent or off, required a value with Flagged on, and kept Close unavailable on an unassigned issue with a direct read grant. [Blank Issue walkthrough](specs/frontend.md#acceptance-walkthrough-from-a-blank-issue) · [Condition tests](../OpenKern.Tests/ReusableConditionTests.cs)

- [x] **7. Review, activate and migrate.** Configuration lists pending changes and compares the candidate with the active version. Review reports missing bindings, administrator mapping status, and permitted record impact. Replacement, mapping updates and activation use the inspected proposal revision. Corrections prompt the editor to reconfirm previous state mappings.

  **Verified** by activating a first workspace, then staging an *In Review → Awaiting Approval* migration in Support desk. Maya could review one affected issue. Lukas could see both, confirm their mapping and activate version 2 from the keyboard. The board picked up the new lane. In a two-tab edit, the stale correction received HTTP 412 and reloading showed the other editor’s saved wording. [Browser walkthrough](browser-walkthrough.md) · [Review and concurrency tests](../OpenKern.Tests/MigrationAccessTests.cs)

- [x] **8. Publish workspace appearance and translations.** Appearance previews colors and symbols in light and dark themes. Translations supports manual wording, missing-label filtering, a draft board preview and suggestions for staged labels. Publishing uses the ordinary proposal activation right.

  **Verified** by restoring a default marker, publishing a custom lane marker and reviewing a German label with the provider disabled. A second walkthrough used a local LibreTranslate-compatible fixture for a renamed draft action. The German board kept **Close** until activation, then showed **Schließen** alongside the fallback **In Review**. The two provider protocols are covered by integration tests. [Translation tests](../OpenKern.Tests/TranslationSuggestionTests.cs) · [Appearance and translation screens](specs/frontend.md#appearance-and-translations)

### Verifying each delivery

All 210 Release tests passed with zero skips after the walkthrough review. The published WASM client passed the bundle check and the browser walkthroughs covered a narrow dark-theme review, keyboard activation, live permissions and German fallback. [Local sign-in and access check](../scripts/verify-local-sign-in.py) · [Client publishing checks](frontend-architecture.md#run-and-publish) · [Screen-by-screen backend readiness](specs/frontend-backend-readiness.md)

To repeat the screen review, start the [local demo](../README.md#quick-start) and sign in as `admin`. For the configuration exercises, open **Project management → Configuration** and select Issue.

| Start | Walkthrough | Expected result |
| --- | --- | --- |
| Inventory → Stock → Stock on hand | Open a row on page two, follow its Product or Warehouse, then choose **Return to record**. | The target heading uses its readable display field. Returning opens the same detail on page two. |
| Field rules | Add an inclusive End date comparison alongside the strict comparison. Edit the strict rule to match the inclusive rule, then cancel. | The duplicate cannot be saved. Both original rules remain available. |
| Roles & permissions | Select `reader`, compare it with `editor`, and inspect Resolution and Close. Repeat at phone width using **Navigation**. | Both roles appear side by side. Only the selected role has grant controls. |
| Workflow → Close → Translate action | Switch target languages before entering a translation. | The source stays on Close. The reviewed label appears on the matching language’s board after activation. |
| Shared views | Create a view, give it a navigation icon and translated name, then remove it before staging. | Review has no dangling references to the removed view. |

### After the specified screens

The live document workspace supports active type collections, creating the first record without definition-read access, opening a record URL, editing permitted fields, selecting references, moving an Issue or Stock record from its parent’s related list, inspecting the actor, time, field changes, and snapshot for a committed revision, and archiving and restoring records through the workspace Archive. Workspace search finds text and full or partial document numbers regardless of case across readable records, with type and archive filters and a record preview. The browser also searches within collections, changes individual links in multi-valued references, exports authorized shared views as CSV, and cancels pending requests with confirmation. [Browser results for v0.1.0-rc.1](specs/document-workspace.md#browser-checks-for-v010-rc1) Administrative operations such as delivery retry and field purge have separate API scenarios. [Document workspace requirements](specs/document-workspace.md) · [Existing API scenarios](specs/README.md)

File attachments, validation against other documents’ business fields, and broader installation governance remain future product decisions. [Product boundary](requirements.md#product-boundary-and-milestones)

## Keeping the roadmap current

When a step passes its acceptance case and the full suite, move it to **Delivered** with its commit and test or walkthrough. Keep application-specific behavior in the example definitions and external services so the same kernel continues to serve both applications.
