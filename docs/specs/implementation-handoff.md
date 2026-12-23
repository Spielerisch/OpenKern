# First implementation handoff

**Accepted on 26 November 2026.** The first deliverable is a contributor importing either shipped JSON file, inspecting it, activating version 1, and reading it back from PostgreSQL. This establishes a controller, component contracts, authorization, a transaction boundary, and an acceptance test against the same operation. [Contributor walkthrough](workspaces.md#from-a-checkout-to-two-live-workspaces)

## 1. Deliver definition validation first

Give DefinitionExchange a contract that accepts the portable JSON and returns either a typed workspace definition or a list of issues. Each issue carries a stable code, a JSON Pointer into the submitted definition, and a caller-readable message.

Validate the published schema, then resolve names within the candidate: reference targets, unique and required field lists, the initial state and transition endpoints, role references, claim mappings, and document and transition grants. Destination names resolve in the target environment before activation. A valid definition can be imported and reviewed while a binding is missing.

**Done when:** both shipped files pass. Change the issue’s `close.to` to `missing` and the inventory stock field’s `targetType` to `missing` in separate test copies. Each produces an `unknown_reference` issue at the offending property. Validation performs zero writes.

## 2. Deliver one REST flow

Use authenticated requests, server-generated UUIDs for workspace and proposal IDs, and integer active versions beginning at 1. The create request body is the example JSON file itself.

| Operation | Request and successful response |
| --- | --- |
| Create and stage | `POST /api/workspaces` with the contents of `examples/issue-tracker.json`. Return `201`, a `Location` header pointing to the staged proposal, and `{"workspaceId":"<w>","proposalId":"<p>","activeVersion":null}`. |
| Inspect | `GET /api/workspaces/{w}/proposals/{p}`. Return `200` with `proposalId`, `revision`, `baseVersion` (initially null), `definition`, `ready`, `hasAdminMapping`, and `missingDestinations`. A pending initial proposal is ready once its bootstrap Admin mapping and destination bindings are in place. An unbound issue-review receiver yields `ready: false` and its name in the list. |
| Correct before activation | `PUT /api/workspaces/{w}/proposals/{p}` with the complete corrected definition. Return the same workspace and proposal IDs and `baseVersion: null`. A validation failure preserves the staged definition. Inspect again to see readiness. |
| Activate | `POST /api/workspaces/{w}/proposals/{p}/apply` with `{"mappings":[]}` for the initial definition. Recheck readiness and return `200` with `{"workspaceId":"<w>","activeVersion":1}`. |
| Read back | `GET /api/workspaces/{w}/definition` returns `200` with `{"version":1,"definition":{…}}`. The returned definition must be semantically equal to the submitted JSON. Before initial activation, an authorized caller receives `409 definition_inactive`. |

All API clients must send the preview’s quoted revision in `If-Match` for corrections, mapping updates, backfills and activation. An omitted header returns `428 proposal_revision_required`. A stale write returns `412 proposal_changed`. Save changed mappings and inspect the new revision before activation. [Proposal review contract](workspaces.md#from-a-checkout-to-two-live-workspaces)

For this flow, malformed JSON returns `400`, schema or reference errors return `422`, and a blocked activation returns `409`. An invalid initial import persists neither workspace nor proposal. A failed activation keeps the proposal available. Use Problem Details with a trace ID and a stable code. For example, a semantic error includes `"errors":[{"code":"unknown_reference","path":"/documentTypes/issue/workflow/transitions/close/to","message":"Unknown state 'missing'."}]`. An unauthenticated request returns `401`; an authenticated caller lacking the required right receives `403`. Migration diagnostics follow the live access rules. [Preview disclosure](access.md#migration-preview-access)

Example request to stage the initial proposal:

```sh
curl -i "$OPENKERN_URL/api/workspaces" -H "Authorization: Bearer $TOKEN" \
  -H 'Content-Type: application/json' --data-binary @examples/issue-tracker.json
```

**Bootstrap authority.** Creating a workspace requires the installation’s creation right. Until first activation, its creator may inspect, replace and apply that initial proposal while they hold the creation right. Binding endpoints and credentials requires separate destination-management authority. Once active, definition reads require `readDefinition` and subsequent applies require `applyMigration`. Startup provisioning with a valid Admin mapping and resolved bindings uses the same validation and activation contracts in one transaction so the workspace starts active.

| Component contract | Inputs → result |
| --- | --- |
| DefinitionExchange validates | Portable JSON → typed definition or issues. The import controller passes the validated definition to Workspaces. |
| Workspaces creates | Validated definition and effective actor → workspace and initial proposal IDs. Owns the creation transaction and calls DefinitionProposals to stage. |
| DefinitionProposals stages and reviews | Workspace, candidate, base version → stored proposal. Workspace, proposal ID, reviewer → readiness and authorized diagnostics. Consult Destinations for binding resolution. |
| DefinitionMigrations applies | Workspace, proposal ID, reviewed revision, actor → committed active version or an authorized problem. Recheck the revision and saved mappings inside the transaction, call Configuration to activate, mark the proposal applied through DefinitionProposals, and append WorkspaceHistory. |
| Configuration reads | Workspace and authorized reader → active version and portable definition. |

Map the workspace identity, proposal, definition version, active-version pointer, and audit entry in their owning components. Store the definition payload as PostgreSQL `jsonb`, and key immutable definition versions by workspace and version. Generate the initial EF Core migration from these mappings. [Persistence conventions](../architecture.md#database-schema-changes)

## 3. Shared write protocol

The outer business operation opens a PostgreSQL transaction through shared persistence. Each participating component uses the same scoped EF Core context and transaction. The outer operation commits once. Use serializable isolation for commands whose decisions span rows, including workspace activation, admin handover, and document writes. Read the active definition, grants, and affected records within that transaction. Retry serialization failures from a fresh context and re-evaluate all conditions, with three total attempts before returning `503`. External HTTP delivery begins after commit.

For a document write, accept optional `expectedRevision` in the request and an optional UUID `Idempotency-Key` header. Authenticate, check receipt access, and look up the key before comparing revisions. On a new key, authorize the operation, compare and advance the revision atomically, and persist history, receipt, and any outbox event together. A stale revision returns `409 stale_revision`. Enforce uniqueness in PostgreSQL. If identical requests race for the same key, the losing transaction rolls back and reads the winning receipt.

## 4. Accepted product decisions

| Decision | Policy | Acceptance boundary |
| --- | --- | --- |
| Last active human admin | Count distinct human subjects by trusted issuer and subject ID. Use an installation-configured trusted claim to distinguish people from clients, the latest identity evidence OpenKern has observed, and the candidate workspace grants. Count a person only after verified sign-in and while they have both management and assignment rights. A configured Admin mapping bootstraps a new workspace immediately. Protect that mapping until another human is verified or an operator exercises audited recovery. | A service account cannot replace the last human. After a second human signs in and qualifies, the first can step down. A subsequent external identity-provider lockout uses recovery. This policy relies on observed identity evidence and cannot detect an unreported external deactivation immediately. |
| Request ID reuse | For document writes, scope the key to workspace and effective actor (issuer plus subject). Keep a metadata-only receipt for the workspace lifetime so a delayed inventory retry cannot apply twice. Bind the key to the operation, target, expected revision, and canonical request payload using a keyed digest. Retain the original status and identifiers, including revision or pending-attempt ID. | Same key and input returns the original receipt, even after later revisions. Changed input returns `409 request_id_reused`. A different actor cannot retrieve that receipt. Replay requires current access to the workspace; reading business values always requires current document and field rights. Storage grows by one small receipt per successful keyed command. |
| Permission revoked during a check | At final acceptance, re-evaluate the **original submitter** against the current definition, assignments, direct grants, and latest trusted claims known to the kernel. Check the transition right and each proposed field edit. If a required right was lost, cancel the attempt and record the reason. | Revoke Lukas’s Resolution edit right while his proposed Resolution is pending, then accept the check. The source state and original values survive, the lock releases, history records cancellation, and zero transition notifications are queued. Revoking an unrelated right still permits a valid transition. |

## Acceptance gates

Add the REST integration tests to `OpenKern.Tests` in the solution. Give each run an isolated PostgreSQL database, apply the checked-in EF migrations, and supply the named destination bindings through test-host configuration. Run the suite with `dotnet test OpenKern.slnx`.

1. **Import and readback.** From a database created by the EF migration, use the real REST host and PostgreSQL to import both files into separate workspaces. An unbound destination permits review and blocks apply. Bind it, activate, restart the host, and read version 1 back under the appropriate workspace identity. Verify a configuration-only actor gains no document read right.
2. **Atomicity and retries.** Fail activation after staging the new version for persistence but before commit. From a separate connection, verify the proposal is still pending and neither the active pointer nor the activation audit entry was committed. For document writes, race two callers at the same expected revision, race two identical keyed retries, and force an outbox write failure. Assert the winning revision, history, receipt, and delivery counts after each race or rollback.
3. **Next workflow slice.** Use two callers from the shipped fixture. The `issue-closers` caller can read Resolution and run `close`. An `issue-editors` caller can supply Resolution and cancel a pending attempt using `cancelTransition`. Exercise close-only, cancellation, permission revocation, and late acceptance. [Issue acceptance scenarios](workflows.md#closing-an-issue)
