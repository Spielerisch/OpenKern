# Identity and access

**Owners.** Authorization evaluates actions. RoleAssignments owns assignments to people and clients. DocumentGrants owns direct grants. AdminRecovery repairs an administrator mapping. WorkspaceHistory records administrative actions and protects reads of that history. Authentication supplies the effective actor from the installation’s trusted OpenID Connect provider. [Architecture](../architecture.md#access-and-administrative-history)

## Where authentication applies

Every business API endpoint requires a bearer token from the trusted issuer for the configured audience. New endpoints inherit the host’s authentication policy. The portable schema and development OpenAPI description are public. The OpenAPI description declares bearer authentication for API calls.

The browser uses the signed-in person’s token for workspace discovery, views, documents and transitions. The same gateway forwards requests for definitions, assignments, history, exports and deliveries. Walkthrough seeding and external review use separate service identities. Installation startup imports record the reserved startup-provisioning actor. A checked transition records the submitting issuer and subject on the attempt. Approval rechecks that person’s current permissions and records the same identity on the committed revision. [API coverage test](../../OpenKern.Tests/HostTests.cs) · [Checked transition tests](../../OpenKern.Tests/RequestCloseTests.cs)

## Decision rule

For the requested workspace, document, and action, find applicable grants from roles and direct grants. Allow the action when at least one grant matches and **every applicable restriction** passes. Reuse this decision for REST commands, read projections, checks, and historical reads.

| Given | When | Expected result |
| --- | --- | --- |
| Authors may read their own expense claims. Finance may read submitted claims. | A Finance user reads their own draft, another person’s draft, and that person’s submitted claim. | Allow the first and third reads. Deny the second. Creator, assignee, and state predicates refer to the document under evaluation. |
| A direct grant permits reading a payroll document. Salary requires an additional permission. | The grantee reads the document and follows a link from it. | Omit Salary unless the extra permission is granted. Independently authorize the linked target. |
| Edit includes visible, editable fields. Resolution is editable only in a named set of states. | An editor changes Resolution in an allowed state and then in a newly added state. | Accept the first change. Reject the second until the definition explicitly includes the new state. |
| A caller may create documents or edit workspace configuration. | They attempt to read a document using those grants alone. | Deny the read. This boundary also covers data in migration diagnostics. Document history additionally requires history permission, and bulk export additionally requires export permission. |
| An app acts under Lukas’s identity. An inventory service later writes using its own credentials. | Each creates or changes a document. | Record Lukas for the delegated action and the technical user for the service action. Record the creator on creation. |

### Configure document and field access

Each role can grant type-wide document actions and add conditional read grants under `documents.{typeId}.readWhen`. Each condition selects the document’s creator (`{"creator":true}`), a text field containing the current OIDC subject (`{"assigneeField":"assignee"}`), or workflow states (`{"states":["submitted"]}`). Matching any grant gives read access subject to the type’s `actionStates.read` restriction. Creator matching uses the issuer and subject from the creation revision. Reassignment changes the next document read, reverse list, and shared view.

A type’s `actionStates` maps document actions to permitted states. A field’s `readStates`, `editStates`, `readRoles`, and `editRoles` narrow its visibility and editability. An omitted list adds no restriction. On a transition the kernel checks field edits in the source state. Creation checks the initial state and restoration checks proposed corrections in the restored state. History uses the current document’s state. In the issue tracker, assign `issue-assignees` to read assigned issues and run `myOpenIssues`. Resolution can be supplied while closing and is locked once the issue is done. [Definition](../../examples/issue-tracker.json) · [PostgreSQL checks](../../OpenKern.Tests/DocumentPolicyTests.cs)

### Keep archived states available to permissions

Archive actions check the captured state. To retain access to archived issues after renaming `inReview` to `awaitingApproval`, add `"historicalStates":["inReview"]` to the issue type. Include `inReview` in the relevant state restrictions, for example `"actionStates":{"restore":["inReview","awaitingApproval"]}`. The user still needs the restore grant and must select a current destination state. Corrections use the destination’s edit rules.

Historical IDs are valid in `actionStates` for `read`, `readHistory`, `restore`, `redactArchived` and `deleteArchived`, in field `readStates` and in role `readWhen` state lists. They must be distinct from all current workflow states. They cannot serve as initial states, transitions, restore destinations or active migration targets. [Migration checks](workspaces.md#replacing-a-state-in-a-live-workspace)

In the document type editor, expand **Action availability by state** and add the former ID under **Historical states**. Select the applicable permissions and save the draft. The former ID also appears in role and field read controls.

### Assign a data administrator

Use the **Data administrator** preset when a person needs to see every input to a migration and correct data in the record editor. The role applies to one workspace. Its `administerData` action grants read, edit and revision-history access across existing and future document types, including fields restricted by role, state or record conditions. Search, tables, reference pickers and migration previews use the same access. Archived records and retained revisions can be inspected. Editing active records still enforces validation, uniqueness, revision checks and pending-transition locks.

The preset also grants `readDefinition`, `editDefinition` and `applyMigration`. Role management, assignment, export, transitions and destructive operations each require their own grants. Choose a trusted operator for this role because they can read restricted values at any time they hold it.

In **Roles & permissions → Roles and claim mappings**, add a role, enter an ID such as `dataAdmin`, and select **Data administrator** under **Workspace permissions**. Map the role to the operator’s sign-in claim and activate the role proposal. An administrator can also assign an already active role directly to an issuer and subject through the role assignments API. Removing the operator’s last grant takes effect on the next request, including activation of a previously reviewed migration.

### Reuse a condition for reads, edits and Close

Save conditions by stable ID under `documentTypes.issue.conditions`. Each has a display label, a field on that type, and either a literal value or the current caller’s subject. Text and Boolean fields support `equals` and `notEquals`. A missing field matches neither operator. A binding must resolve within its document type, including after a proposal is rebased.

```json
{
  "assigned": { "label": "Caller is the assignee", "field": "assignee", "operator": "equals", "actor": "subject" },
  "flag": { "label": "Issue is flagged", "field": "flagged", "operator": "equals", "value": true }
}
```

To configure the frontend walkthrough, add the Boolean field `flagged` to Issue and make the following choices in a workspace proposal. The shipped issue tracker uses the named assignee read condition and retains its unconditional Resolution requirement for the original headless walkthrough.

| Setting within the definition | Value | Effect |
| --- | --- | --- |
| `roles.assignee.documents.issue.readWhen` | `[{"condition":"assigned"}]` | Grants read on assigned issues. Other role and direct read grants still apply. |
| `roles.assignee.documents.issue.conditionalTransitions` | `{"close":"assigned"}` | Grants this role Close on assigned issues. For an unconditional grant, list `close` in the role’s `transitions` instead. |
| `documentTypes.issue.fields.resolution.editWhen` | `"assigned"` | Further restricts existing edit rights. Give a role read access to Resolution if it should see the value. |
| `documentTypes.issue.workflow.transitions.close.runWhen` | `"assigned"` | Restricts Close for every grant, including an Editor’s unconditional grant. |
| `documentTypes.issue.workflow.transitions.close.requiredFieldsWhen` | `{"resolution":"flag"}` | Requires Resolution when the proposed issue is flagged. Remove Resolution from unconditional `requiredFields` for the Flagged-only policy. |

Field edit permission and the right to run a transition use the stored document in its source state. On creation the submitted fields provide the initial record. Conditional requirements evaluate the merged, validated fields, including edits submitted with Close. The final acceptance of an external check repeats both evaluations under the original submitter’s current permissions. A hidden input yields a generic validation error.

Document reads and shared-view rows return `capabilities.editableFields`, `capabilities.transitions` keyed by allowed transition ID with visible `requiredFields`, and `capabilities.pending`. For example, a caller who can close an assigned, flagged issue may see `"close":{"requiredFields":["resolution"]}` while Resolution is read-only. An archived or pending record offers no edits or transitions. These results describe the current record. The write rechecks permission and validates the final values.

The library’s **Used by** list comes from the bindings in the draft definition. Editing the expression behind a read grant, field edit restriction, or transition permission requires `manageRoles` as well as definition editing rights. A condition used solely for validation follows ordinary definition editing rights. [Frontend walkthrough](frontend.md#acceptance-walkthrough-from-a-blank-issue) · [Acceptance tests](../../OpenKern.Tests/ReusableConditionTests.cs)

## Migration preview access

Configuration reviewers can inspect the proposed definition, mappings, and the proposal's overall readiness. OpenKern validates the candidate against **all active documents**. For every preview read and failed apply, authorize the caller-facing response using the **current live** workspace, document, and field rules. A permission proposed by the candidate has no effect on this decision.

| Reviewer’s current access | What the reviewer can see |
| --- | --- |
| Configuration access only, or a particular document is unreadable | Show the definition changes and overall *ready* or *blocked* status. Omit the unreadable document entirely, including its ID, number, state, result, and any contribution to caller-visible counts or pages. |
| The document is readable, but a validation result depends on a hidden field | Omit that result, including its field path, values, rule name, message, and any document-level verdict that would reveal it. The reviewer may inspect the rule as configuration. A diagnostic tying that rule to this document requires access to every input it reveals. |
| The document and the inputs to a result are readable | Show the document identifier and the actionable result, such as “Title is required.” If another result on the same document is restricted, return only the independently disclosable results. A passing visible check only establishes that check passed. |

Apply the same projection to totals, grouped reasons, bulk-mapping impact, and Problem Details. Where a check uses a hidden input, use the same document-level response shape whether that check passes or fails. A readable field name on an error does not make a comparison against a hidden field disclosable. Only the overall readiness signal reflects hidden failures. If no reason is disclosable, preview shows “Proposal is blocked”. An authorized data steward can open the same proposal under their own permissions to investigate.

**Try with the issue tracker.** Create two issues with empty Resolution. Stage a copy of the shipped definition with `required: true` on the Resolution field. Use the sample `reviewer` role and give it to a caller with a direct read grant on just one issue. The live field restriction permits editors, closers, and receivers to see Resolution. The reviewer can see the proposed required-field rule in the definition and that activation is blocked. Neither issue is identified as failing that rule. A reviewer who also holds the editor role can see both issues and diagnose both failures. [Example definition](../../examples/issue-tracker.json)

**Acceptance.** In an active workspace, stage a proposal with a missing Title on a readable issue, a failed comparison involving a hidden field on that issue, and a failure on an unreadable issue. A fully authorized reviewer can diagnose all three. A reviewer with access only to the first issue and Title sees only the Title failure. A configuration-only reviewer sees the same blocked status and no document diagnostics.

Have an authorized editor fix the Title, leaving only the hidden failures. Verify the following with two authenticated callers. [REST contract](implementation-handoff.md#2-deliver-one-rest-flow)

| Live workspace permissions | Preview | Apply |
| --- | --- | --- |
| `readDefinition` only | `200` with `ready: false` and no document diagnostics. | `403` for lack of `applyMigration`. Omit readiness and validation details from the denial. |
| `readDefinition` and `applyMigration`, with the same limited visibility into the failures | `200` with `ready: false` and no document diagnostics. | `409` with “Proposal is blocked” and a trace ID. Omit the hidden reasons. |

Both attempts leave the proposal pending and the live definition active. Changing the proposal to grant broader reads must not reveal extra details. Granting or revoking actual live access changes the next preview.

## Administration and recovery

- **Separate rights.** A role manager may change the permissions attached to roles. Assigning a role to a person or client, or changing a claim-to-role mapping, requires the assignment right. Record mapping changes, grants, and revocations in workspace history. A grant made in workspace A confers access only in A.
- **Last administrator.** If Lukas is the sole active human able to both manage and assign roles, reject a change that removes either ability. Count distinct issuer and subject pairs after verified sign-in, using the installation’s trusted human claim, the latest identity evidence observed by the kernel, and the candidate grants. A second qualifying human permits Lukas to step down. Protect the bootstrap Admin mapping until another human is verified or audited recovery repairs it. A technical client with both rights cannot satisfy the human-admin condition.
- **External lockout.** If an identity-provider change invalidates the Admin mapping, a Kern-wide operator with recovery permission can repair it. The repair is auditable and grants the operator no document read access. Reading the audit requires workspace-history permission.

### Assign and review workspace roles

Use `/api/workspaces/{workspaceId}/role-assignments` with the active `assignRoles` right. PUT `{"issuer":"https://trusted.example","subject":"mira","roleId":"editor"}` to grant the role. DELETE with the same body to revoke it. Both return `204`. Repeating an unchanged assignment leaves a single audit entry. GET lists direct assignments in that workspace. The issuer must match the installation’s authenticated issuer. The subject can identify a person or a service.

The next request combines direct roles with live OIDC claim mappings. A pending workflow check repeats this evaluation for its original submitter before committing. Removing any role from a live definition requires **both** `manageRoles` and `assignRoles` when staging, replacing or activating a proposal, even when the role has no direct assignments. This prevents a caller from using a permission result to learn whether the role is assigned. Only reviewers with `assignRoles` can see entries in `affectedAssignments`. An empty list can also mean the caller lacks that permission. [Review tests](../../OpenKern.Tests/ProposalReviewTests.cs)

The reviewed revision covers the proposal and active version. Direct assignments can change independently while the review is open. Apply rechecks current assignments, revokes them in the same transaction as activation, and records a `role_revoked` event for each affected subject and role with the proposal ID. Assign a replacement before apply if the subject should retain access.

At final acceptance, the worker compares the submitter’s issuer with the issuer in the installation’s OIDC discovery metadata. A replacement issuer cancels the old issuer’s pending transition with `permission_revoked`. Signing-key rotation under the same issuer preserves the submitter’s eligibility. If the worker cannot obtain usable metadata, it keeps the attempt pending and retries the same check ID, subject to the workflow deadline. [PostgreSQL issuer-change tests](../../OpenKern.Tests/PendingIssuerTests.cs)

Set `Administration__HumanClaim` and `Administration__HumanValue` to a trusted marker for people. For example, hand administration to Mira by assigning roles that together grant `manageRoles` and `assignRoles`. Have her call the workspace with a signed token containing the marker. The kernel uses her issuer, subject and latest observed evidence to check changes to either assignments or definitions. Competing revocations are checked against the committed result.

For a handover to a new OIDC group, stage the proposed mapping and have the replacement administrator call the workspace with a fresh signed token. This verifies the proposed administrative claim even if the API returns `403` under the live definition. The group receives its workspace rights on activation. If a newer token omits the claim before activation, apply rechecks the handover and blocks it.

### Repair an administrator binding

Configure the installation's `AdminRecovery__Claim` and `AdminRecovery__Value` with the OIDC claim that authorizes recovery operators. Recovery is disabled when either setting is empty. An operator starts with GET `/api/workspaces/{workspaceId}/admin-recovery` to find the current version and administrative bindings, then posts the following JSON to the same endpoint.

```json
{
  "expectedVersion": 3,
  "previousClaim": "groups",
  "previousValue": "old-workspace-admins",
  "claim": "groups",
  "value": "current-workspace-admins"
}
```

Supply both previous binding fields to replace its administrative mappings. Omit both to add a binding when the workspace relied on individual administrators. The response gives the new version and role ID. A stale version returns `409 definition_changed`. Recovery creates a workspace role with the rights to read and edit the definition, apply a migration, manage roles and assign roles. The replacement binding receives no business data permissions, including when the old Admin role carried them. The operator can run the repair using the installation credential alone. The `admin_mapping_recovered` event records the effective operator, time, new role ID and definition version. The versioned definition retains the repaired claim mapping. [Role and handover tests](../../OpenKern.Tests/RoleAdministrationTests.cs) · [Recovery test](../../OpenKern.Tests/AdminRecoveryTests.cs)
