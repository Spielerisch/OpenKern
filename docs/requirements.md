# OpenKern product requirements

OpenKern is an open-source, headless business application kernel. A **workspace** is one application with its own definition, documents, roles, and permissions. An issue tracker and an inventory application must be able to run on the same kernel through different workspace definitions.

Lukas, the reference user, understands his business and is comfortable configuring an application. He should be able to obtain a working definition from the project documentation and a published JSON schema, import it, inspect its effects, and put it into use. An external AI tool can help him author the definition. JSON is the transport for import, export, and startup provisioning. The same application model also supports configuration through a UI.

## Product boundary and milestones

| Owner | Responsibility | Example |
| --- | --- | --- |
| OpenKern | Enforce access, validation, document revisions, workflow transitions, auditability, and delivery of integration events. | Verify that a caller may close an issue and that its required fields are set. |
| Workspace definition | Describe document types, fields, relationships, workflows, permissions, views, and integrations in business terms. | Require a Resolution to close an issue. Define a stock record with no workflow. |
| External service | Make application-specific decisions, perform calculations, and coordinate writes across documents or workspaces. | Calculate how a sale changes stock, then update the stock record as a technical user. |

The **first milestone is headless**. Starting from the documentation, a contributor must be able to find the published schema and both example definitions, import them into separate workspaces on one kernel build, preview a change against live issues, supply a mapping, and explicitly activate it. The issue’s identity and history survive, and the inventory workspace keeps its definition and data. The contributor should be able to trace each step to its owning components. [Walkthrough and fixtures](specs/workspaces.md#from-a-checkout-to-two-live-workspaces)

Before go-live, provide a ready-to-use Jira-style issue tracker. The later UI should support creating a workspace from scratch, editing definitions, and working with documents through configurable tables and boards. File attachments and validation against fields on other documents are future work. Broader Kern-wide governance rules can follow the installation and workspace boundaries below.

## Installation, identity, and administration

- **Installation.** Kern-wide configuration selects one trusted OpenID Connect provider and determines who can create workspaces. A workspace can map claims from that provider to its own roles. Each workspace grants access independently.
- **Actors.** An operation has one effective actor. An app acting under Lukas’s identity is recorded as Lukas. A service using its own identity is recorded as that technical user. Creation records the actor, which makes “caller is the creator” available in permission rules.
- **Roles.** Workspaces can freely define roles. Managing the permissions attached to roles and assigning roles to people or API clients are separate workspace-wide rights. The definition carries roles, permissions, and claim mappings. Assignments to individual people and clients belong to the workspace where they were made.
- **Administration.** An administrator receives the permissions of their role. Permission to read or edit configuration grants no implicit access to business data. Changing a claim-to-role mapping requires the role-assignment right and is audited. Removing a role requires both management and assignment rights, even for an unassigned role.
- **Last admin.** Reject workspace changes that would remove the last active human able to both manage and assign roles. An admin can step down after another verified human has those rights under the candidate grants. Count distinct issuer and subject pairs using verified sign-in, the installation’s trusted human claim, and the latest identity evidence observed by the kernel. A startup-provisioned workspace is active immediately with its configured Admin mapping. If an external identity-provider change causes a lockout, a Kern-wide operator with the recovery permission can repair the mapping. Recovery is audited and confers no document read access.

## Document and field authorization

**Allow an action when at least one applicable grant permits it and every applicable restriction on the action is satisfied.** With no matching grant, access is denied. Grants from roles and direct grants add together. Restrictions belong to document or field actions and can only narrow access.

| Decision | Required behavior |
| --- | --- |
| Access to a document | Support rules for a document type and grants on a specific document. Rules may use the caller’s role or relationship to that document, such as creator or assignee. Links between documents do not confer access. |
| Access to a field | Document read includes fields by default. Document edit includes visible, editable fields by default. A field can require an additional permission or become hidden or read-only. A direct grant on the document still observes these restrictions. |
| Workflow restrictions | A state can further restrict an action on a document or field. Support “only in these states” so a newly added state stays outside the allowed set. A transaction grant is independent of field-edit permission. |
| Distinct actions | Creating and reading are separate grants. Reading document history requires both document read access and the history permission. Bulk CSV export requires its own permission in addition to access to the data. |

For example, authors can read their own expense claims and Finance can read submitted claims. A Finance user can therefore read their own draft. On a readable payroll document, a *Read salary* restriction still hides Salary from a reader who lacks that grant. An issue editor can likewise be prevented from editing Resolution once the issue is closed.

## Documents, fields, and relationships

The browser must let a member create and edit permitted documents from their type, shared view, or related list. A create-only user must be able to submit a first record without definition-read access. An editor must be able to follow a reference, inspect a revision, and recover from a stale or uncertain write. Both shipped workspaces use the same controls and authorization contracts. [Document workspace specification and acceptance cases](specs/document-workspace.md)

**Identity and fields.** Each document has a stable ID. Its type can issue a human-readable document number from one prefix and sequence per type per workspace. An issued number is immutable, unique throughout the workspace, searchable by an authorized caller, and reserved after deletion. Changing the prefix affects future numbers and continues the sequence. Field definitions have stable string IDs and separate display labels. Relabeling a field, document type, or transaction preserves its identity and existing data.

**Workspace languages.** A versioned definition may name a default language and supply translations for workspace, type, field, state, transition, role, and shared-view labels. Clients can request a language and receive a fallback for each missing label. Document values stay as authored. Permissions and workflow actions use the same IDs in every language.

An installation may configure a translation provider. A definition editor can request a suggestion for one label, review the wording, and choose what to include in a proposal. Applying the proposal publishes the translation. Manual entry works with suggestions turned off.

**Validation.** Support validation on every save and additional validation for a specific transaction. Rules evaluate the document being saved, including proposed values. For example, an end date can be required to follow a start date on save, while Resolution becomes required only to close an issue. Definitions must accommodate the examples’ text, Boolean, quantity, date, and reference fields.

**Uniqueness.** A type can declare a field or combination of fields unique within its workspace. Enforce uniqueness under concurrent writes. An optional unique field can be blank on multiple documents. A compound rule applies when all its fields are set. Archived records reserve values by default. An active-only option permits reuse and requires any conflict to be resolved during restoration.

**Safe writes.** A caller can require an expected revision so a stale edit fails. A document caller can supply a UUID idempotency key scoped to the workspace and effective actor. Keep a metadata-only receipt for the workspace lifetime. With current workspace access, an identical retry returns the original receipt, and reuse for different input returns a conflict. In the first milestone an external service coordinates and retries operations that span several documents.

**Relationships.** References stay within the workspace. Define each relationship once as a field on its owning document. Support one-to-many and many-to-many links, with the reverse list derived from the same links. Readers only see links they are authorized to see. Editing from either side requires permission to edit the owning field. Creating or changing a link also requires read access to the new target.

- A definition can limit new links by the target’s workflow state. Eligibility rules do not inspect the target’s business fields. Archiving a target prevents new links. Existing links survive a later state change or archival.
- If the reader can see the reference field but cannot read the target, hide the reference by default. The definition may instead show the target ID marked *access restricted*.
- For deletion of a referenced archived record, the relationship can block the purge or preserve the target ID with a *deleted* marker.

## Workflows, checks, and notifications

A document type may have no workflow. A type with a workflow owns its definition and has exactly one starting state. Each transaction has one source state and one destination state. An ordinary field edit is a separate action. Multiple transactions can share a source and destination and have different permissions, validations, and integrations.

A caller with transaction permission can move a document whose validations pass, even without field-edit permission. A caller may also submit permitted field edits with the transition, such as filling in Resolution while closing an issue. Commit these edits and the state change together, with both reflected in history.

| Integration | When it runs | Effect |
| --- | --- | --- |
| Check | Before a transition on an existing document commits | All configured checks must accept. An explicit decline ends the attempt. An unavailable receiver leaves it pending for retry. Creation does not run external checks. |
| Notification | On document creation or a configured workflow transition | Commit the revision and its outbox event together. Deliver after commit. The document remains available for further writes. |

**Pending checks.** Use an outbox to deliver checks. Lock the document against edits while the transition is pending. The configured receiver accepts or declines in its response to the check request. A decline can include a caller-facing reason. Show a generic decline otherwise and limit technical diagnostics to authorized operators. A caller with cancellation permission can cancel a pending attempt. An optional transaction deadline cancels an expired attempt. On decline or cancellation, release the lock and discard only the edits proposed with that attempt. Record cancellations and timeouts in history. At final acceptance, recheck the original submitter’s transition and proposed field-edit permissions. Losing a required permission cancels the attempt with an audited reason. A late acceptance cannot revive the attempt.

**Destinations and data access.** Definitions refer to named destinations. Registering endpoints and managing credentials requires a separate permission from editing workflows. Bind destinations in the target environment and keep credentials out of exported definitions. Allow import and review with missing bindings, and require them to be resolved before activation.

The receiver can use OAuth client credentials to obtain an access token from the installation’s identity provider. It reads data as its own technical user. For a check, send a check ID that lets the assigned receiver fetch the proposed values it has permission to read. For a notification, send the document ID and committed revision number. Fetching that revision returns the values at that point and identifies the event or transaction that produced it. Apply current document, field, and history permissions to historical reads and honor subsequent purges.

**Delivery.** Deliver notifications in revision order per document and destination. An acknowledgment confirms receipt. The client may fetch and process the revision later. Until acknowledgment, retry that notification and hold later ones for the same document and destination. Other documents and destinations can proceed. A separately authorized operator can explicitly skip a failed delivery to release the next one. Record the actor, reason, destination, document, and revision, and distinguish skipped deliveries from acknowledged ones.

## History, archiving, and erasure

- **Document history** records the effective actor, time, action, and field changes with old and new values. For transitions, retain the transaction identity and source and destination states. At read time, omit a hidden field’s change entirely. When one edit touches a hidden field and a visible one, show only the visible change.
- **Workspace history** records changes to rules and access, including configuration changes, role grants and revocations, applied migrations, and purges. Reading this history requires its own permission. Audit records must identify an administrative action even when the affected business values have been erased.
- **Archive** is a kernel action outside the workflow. It preserves the document’s state and its field names and values as they appeared at archival. Archived documents are read-only to ordinary callers and cannot perform workflow transactions. Current permissions govern all reads.
- **Restore** has a separate permission from archive. Validate against the current definition, including uniqueness and valid workflow states. Accept corrections and restore in one action. A failed restore leaves the archived document untouched.
- **Compliance actions** have explicit permissions to alter or delete an archived record. Redacting a value also erases it from historical reads while retaining the identity and time of the redaction. Deleting an archived document erases its contents and change history. Keep a deletion entry with its ID, reserved number, actor, and time.
- **Retiring a field** removes it from active use and preserves historical and archived values. Its stable ID retains its access restrictions. Authorized administrators can change those restrictions while it is retired. Audit the policy change and use the current rules on every read. Losing *Read salary*, for example, hides historical Salary values from the next read onward.
- **Purging a retired field** removes its business values from current documents, archives, revision history and staged workflow data for one document type in one workspace. Request and execution require separate permissions, distinct from editing definitions and applying migrations. One person may hold both. Audit the operation without including the erased values. Fixed backfill literals can remain in proposal configuration. [Purge scope](specs/history.md#retirement-and-erasure)

## Definition changes and migrations

1. **Stage.** Import a revised definition into an existing workspace as a proposal. Changed startup definitions can also propose migrations. Restarting with unchanged startup input preserves edits made in the workspace. Allow multiple pending proposals to coexist.
2. **Compare.** Compare a proposal with its base version. Use the current live definition as the baseline for an unversioned import. Preserve unrelated changes made from the same base. If proposals conflict, keep the affected proposal pending for resolution.
3. **Review.** The live definition remains usable for creation, edits, and transitions. Validate all active documents. Show the reviewer the proposal’s overall readiness and only the document results, counts, and explanations permitted by their current live read rights. Omit hidden documents and diagnostics that depend on hidden fields, including in apply errors. Support bulk mappings, including mapping issues from a removed workflow state to another state even if the current workflow has no such transaction. [Preview disclosure rules](specs/access.md#migration-preview-access)
4. **Apply.** A caller with permission explicitly applies the proposal. Recheck against the current workspace and require every active document to be valid before activating the definition and its mappings together. Record the applied migration and revalidate outstanding proposals. Archived documents stay untouched and are checked when restored.

| Proposed change | Effect on apply |
| --- | --- |
| An existing field ID is omitted | Identify the retirement in review. Retire the field on apply and preserve archived and historical values under current access rules. Removing those business values requires a separate purge. |
| A workflow state is replaced | Bulk-map affected active documents to a valid state. For example, replacing *In Review* with *Awaiting Approval* requires a state migration. Automatically cancel pending transactions bound for the removed state and discard their queued checks. |
| An assigned role is removed | Preview affected people and clients, then revoke those assignments on apply. A caller with role-assignment rights can assign a replacement before applying. Enforce the last-admin rule and audit the revocations. |

## Views, search, and export

- A shared saved view belongs to the definition and works through both the API and the UI. Support caller-relative views such as *My open issues* and field filters such as “Flagged equals true or Description has length greater than three.” Save private views client-side, scoped to the user and workspace.
- Apply current permissions before filtering, sorting, and counting. If the caller has no read access to a filter or sort field, prevent running the view. With access on only some documents, evaluate the view over eligible documents and exclude the others from totals. Searches and views default to active records and can request archived records or both.
- Each type defines its searchable text fields. Return a match or excerpt only if the caller can read the document and matching field. Also support lookups by immutable document number.
- A bulk export streams all permitted rows matching the view as CSV, beyond a single page of results. Evaluate records and permissions as the stream is read. Changes during a long export can affect later rows. CSV is an export format for records. The JSON import provisions or updates application definitions.
- In the later UI, show a shared view as a table or a board with a column per workflow state. Moving a card runs an authorized transaction. If several permitted transactions lead to the chosen state, let the caller choose. Allow permitted edits to required fields in that submission and show a pending transition in its source state until it commits.

## Headless acceptance scenarios

### Issue tracker

1. Import a definition with an Issue type, a Resolution field, and a *Close* transaction from *In Progress* to *Done*. Create an issue in *To Do* and move it to *In Progress*. Lukas can close the issue and edit Resolution. A colleague who can close it but lacks permission to edit Resolution can submit *Close* only after an authorized editor has supplied the value.
2. Lukas submits *Close* with a Resolution. A technical user receives a check ID and can fetch the proposed Resolution under its own permissions. The issue stays locked in *In Progress*. On acceptance, the change commits as one revision and its notification enters the outbox. On a separate cancelled attempt, both the original state and the original Resolution survive.
3. An authorized receiver fetches the notified document ID and revision after later edits. It can identify *Close* and read the committed Resolution, subject to its current rights. A reader lacking field access sees no corresponding field change in history.
4. With other issues still *In Review*, import a revision replacing that state with *Awaiting Approval*. Inspect invalid documents, map them in bulk, and explicitly apply. The issues retain their identities and histories. Archived issues keep their original state until a valid restoration.

### Inventory

1. Configure a Stock type without a workflow. Make *Warehouse + Product* unique. Configure a separate Stocktake type with a counted quantity and a *Draft → In Review → Approved* workflow.
2. Approve a stocktake that counts 10 units where the stock record shows 12. Approval records the stocktake revision and queues a notification. At this point the stock record still shows 12.
3. An external inventory service receives the ID and revision, reads the approved count, calculates the adjustment, and updates the stock record under its own permissions. A stale expected revision prevents an overwrite. Retrying a successful write with the same request ID preserves its original result.

A sale document can use the same notification and document APIs. Neither example requires a change to the OpenKern code to introduce its business rules.
