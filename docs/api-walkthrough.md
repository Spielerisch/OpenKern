# API walkthrough

Use a disposable installation for the migration and erasure exercises. For a seeded browser demo, follow the [quick start](../README.md#quick-start). For your own server, see [configuration](configuration.md) and [database setup](specs/run-headless.md#prepare-the-installation).

## Run the host

```sh
dotnet run --project OpenKern --launch-profile http
```

With the development host running, open [Swagger UI](http://localhost:5092/swagger/) and select **External delivery** or **Full OpenKern API**. The [full OpenAPI document](http://localhost:5092/openapi/v1.json) and [workspace definition schema](http://localhost:5092/schemas/workspace-definition.schema.json) are also available. Use Ctrl+C to stop the host.

### Discover a workspace’s document schemas

To save the active contract, choose **Download OpenAPI JSON** in the workspace’s **Integrations** page or under **Configuration → General**. Both require `readDefinition` permission. The same download is available after selecting a workspace in Swagger. The file contains the OpenAPI 3.1 response from that workspace’s API at the time of download.

Open **Browse workspace document schemas** in Swagger, enter a bearer token with the workspace action `readDefinition`, select **Load workspaces**, and choose a workspace. Under **Schemas**, expand `CreateDocument.issue` in the issue tracker to see its required title and project UUID reference. The list, create, read, and edit operations use the workspace’s concrete types. [Rider walkthrough Swagger](http://localhost:5194/swagger/workspaces/index.html) · [Development host Swagger](http://localhost:5092/swagger/workspaces/index.html)

API consumers can obtain the same OpenAPI 3.1 JSON from `GET /api/workspaces/{workspaceId}/openapi.json` with that bearer token. Use `GET /api/workspaces` to find workspace IDs. The document’s `info.version` is the active definition version. Fetch it again after activation to pick up schema changes. Callers with document access can also use `GET /api/workspaces/{workspaceId}/documents/types` to list the types they can browse or create.

## Import through the API

For a live installation, configure `ConnectionStrings__OpenKern` with a PostgreSQL connection string, `Authentication__Authority` with the trusted HTTPS OIDC issuer, and `Authentication__Audience` with the API audience. Set `WorkspaceCreation__Claim` and `WorkspaceCreation__Value` to the claim and value required to create workspaces. Apply the database schema with `dotnet ef database update --project OpenKern` before serving requests.

Set `OPENKERN_URL` to the host origin and `TOKEN` to an access token for that issuer and audience with workspace creation rights. The following commands start the issue tracker in a running kernel. Repeat them with `examples/inventory.json` to create Inventory on the same build.

```sh
curl --fail-with-body "$OPENKERN_URL/api/workspaces" \
  -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  --data-binary @examples/issue-tracker.json
```

1. Take `workspaceId` and `proposalId` from the `201` response. With the same bearer token, GET `/api/workspaces/{workspaceId}/proposals/{proposalId}` to inspect the candidate and its missing destinations.
2. Supply an absolute HTTPS endpoint (HTTP is allowed on loopback for development) in the host configuration for each missing name under `Destinations:{workspaceId}:{name}:Endpoint`. For the issue tracker the names are `issue-review` and `issue-reporting`. Inventory uses `inventory-service`. The initial definition must also map a claim to roles that together grant `manageRoles` and `assignRoles`. Both examples include such a mapping. Repeat the preview after reloading configuration and check that `ready` is true. Readiness checks the binding locally and does not contact the receiver.
3. POST `{"mappings":[]}` as JSON to `/api/workspaces/{workspaceId}/proposals/{proposalId}/apply`. Send the reviewed `revision` in a quoted `If-Match` header, as in the [catalog walkthrough](../examples/README.md#stage-and-review). Expect `activeVersion: 1`. Every proposal update and activation requires that header. If the host returns `428 proposal_revision_required` or `412 proposal_changed`, inspect the proposal again and use its current revision. Until activation the creator needs to retain the installation creation right to inspect, correct or apply the initial proposal.
4. GET `/api/workspaces/{workspaceId}/definition` with a token whose mapped role grants `readDefinition`. The response contains version 1 and the imported definition. Restarting the host with the same database preserves both workspaces.

## Create, edit, and close an issue

For a runnable walkthrough with a real HTTP check receiver and disposable PostgreSQL database, run `dotnet test OpenKern.Tests --filter FullyQualifiedName~IssueTraversesReviewAndClosesOnlyAfterItsAssignedReceiverAccepts`. For a running installation, use the activated issue workspace and a token with the `issue-editors` group. Each path below is relative to `/api/workspaces/{workspaceId}/documents`.

| Request | JSON body | Result |
| --- | --- | --- |
| `POST /` | `{"typeId":"issue","fields":{"title":"Fix invoice rounding"}}` | `201` with the document ID and revision 1. The issue starts in `todo`. |
| `PATCH /{id}` | `{"expectedRevision":1,"fields":{"title":"Fix tax rounding"}}` | Revision 2, still in `todo`. |
| `POST /{id}/transitions/start` | `{"expectedRevision":2}` | Revision 3 in `inProgress`. |
| `POST /{id}/transitions/close` | `{"expectedRevision":3,"fields":{"resolution":"Round once per invoice"}}` | `202` with an attempt ID. The issue remains at revision 3 while its check is pending. |
| `GET /{id}/attempts/{attemptId}` | | After acceptance, the attempt shows `accepted`. The issue reaches `done` at revision 4. |
| `GET /{id}/history` or `GET /{id}/revisions/4` | | Authorized readers see the actor, transition, states, and permitted field values and changes. |

Supply a UUID in the `Idempotency-Key` header to safely retry a create, edit, or transition. Keep one key per logical write and resend the same body, including its original expected revision. A replay returns the original receipt. Reusing a key for another write returns `409 request_id_reused`. A new write against an old revision returns `409 stale_revision`. Configure `DocumentWrites__ReceiptKey` with a durable base64-encoded secret of at least 32 random bytes and retain it across restarts and kernel instances.

Bind `issue-review` to the check receiver URL and set its `ReceiverSubject` to the technical user's OIDC subject. Its token needs the `issue-services` group to read issue data in the example. The outgoing POST contains `{"checkId":"…"}`. While the attempt is pending, that identity can GET `/api/workspaces/{workspaceId}/checks/{checkId}` for its permitted view of the proposal.

Answer the check with HTTP 200 and `{"accepted":true}` to approve or `{"accepted":false,"reason":"Invoice review is incomplete."}` to decline. HTTP 202 keeps the check pending regardless of the body. OpenKern retries the same check ID after a 202, an empty or malformed reply, a non-2xx response or a transport failure. An editor can cancel with `POST /{id}/attempts/{attemptId}/cancel`. An authorized history reader can list attempts at `GET /{id}/attempts`.

On acceptance, OpenKern commits the document and queues the `issue-reporting` notification together. The notification POST carries `documentId` and `revision`. A 2xx acknowledges delivery. Its receiver can then fetch that exact revision with its own token. Delivery can repeat after a lost acknowledgment, so receivers should recognize a repeated check ID or document/revision pair.

## Open a project and move an issue

Use the activated issue tracker and an `issue-editors` token. The paths below are relative to `/api/workspaces/{workspaceId}/documents`. Substitute the UUIDs returned by the API for the placeholders.

| Request | JSON body | What to check |
| --- | --- | --- |
| `POST /` twice | `{"typeId":"project","fields":{"name":"A"}}`, then the same with name `B` | Both projects start in `open` at revision 1. Keep both project IDs. |
| `POST /` twice | `{"typeId":"issue","fields":{"title":"Fix rounding","project":"<A>"}}`, then the same with another title | Both issues start at revision 1 and point to A. |
| `GET /{A}/incoming?ownerType=issue&field=project` | | The editor sees both issues and `total: 2`. A reader with access to A, the reference field, and only one issue sees one row and `total: 1`. |
| `POST /{A}/incoming/move` | `{"ownerType":"issue","field":"project","documentId":"<issue>","newTargetId":"<B>","expectedRevision":1}` | Supply a UUID `Idempotency-Key`. The receipt reports revision 2. Repeating the request with the same key returns that receipt. |
| `GET /{B}/incoming?ownerType=issue&field=project` | | The moved issue appears here. A’s list now contains the other issue. `GET /{issue}/history` shows one edit with the old and new project IDs. |
| `POST /{B}/transitions/close` | `{"expectedRevision":1}` | B is now `closed` at revision 2. The moved issue stays linked. |
| `POST /` | `{"typeId":"issue","fields":{"title":"Review totals","project":"<B>"}}` | Expect `422 invalid_reference`. Only open projects accept new issues or moves. |
| `POST /{B}/transitions/reopen` | `{"expectedRevision":2}` | B is open again. Repeat the previous create request and expect `201`. |

Each list row contains the active owning document’s ID, number, workflow state, and revision. Read the document by ID for its visible fields. For Inventory, use the warehouse ID with `ownerType=stock&field=warehouse` to list its stock. The same move checks Inventory’s configured uniqueness rule for warehouse and product.

Run `dotnet test OpenKern.Tests --filter 'FullyQualifiedName~ProjectListsCountOnlyVisibleIssuesAndRetryOneMoveAfterRestart|FullyQualifiedName~ClosedProjectsKeepExistingIssues'` for the PostgreSQL walkthrough. [Relationship tests](../OpenKern.Tests/IncomingRelationshipTests.cs)

## Run a shared saved view

With an `issue-assignees` token, Lukas can start at `GET /api/workspaces`, pick Issue tracker, and list `GET /api/workspaces/{workspaceId}/views` to find **My open issues**. The returned view ID opens his board under his existing document permissions. [Discovery and board responses](specs/queries.md#open-my-open-issues-from-sign-in)

With the issue tracker active and an `issue-editors` token, create two issues titled *Alpha* and *Bravo*. Run the shipped *Open issues* view. It selects issues whose workflow state differs from `done` and orders them by title.

```sh
curl --fail-with-body -G "$OPENKERN_URL/api/workspaces/$WORKSPACE_ID/views/run" \
  -H "Authorization: Bearer $TOKEN" \
  --data-urlencode 'viewId=openIssues' --data-urlencode 'limit=1'
```

In a fresh workspace the first page contains *Alpha* in `items[0].fields.title` and reports `total: 2`. Add `offset=1` for *Bravo*. A colleague with a direct read grant on *Bravo* sees it on their first page with a total of one. Archive *Bravo* and repeat with the colleague’s token. The default page is empty. Set `scope=archived` or `scope=both` to include it again.

Inventory’s `stockOnHand` view uses the same endpoint with the Inventory workspace ID and token. It shows warehouse, product, and quantity, ordered by quantity from highest to lowest. To add a view to an existing workspace, edit the definition’s `views` object, stage the definition as a proposal, preview it, and apply it. The active view changes on apply. [View format and access rules](specs/queries.md#shared-views-through-the-api)

Run `dotnet test OpenKern.Tests --filter FullyQualifiedName~SharedOpenIssuesSurvivesActivation` to exercise activation, pagination, archive scope, restart, and grant revocation on PostgreSQL. [Acceptance tests](../OpenKern.Tests/SharedViewTests.cs)

## Migrate the review state in a live workspace

Run `dotnet test OpenKern.Tests --filter FullyQualifiedName~ActiveMigration` to exercise the migration on disposable PostgreSQL. The end-to-end test imports both examples, puts an issue and a stocktake in review, changes the issue workflow, and compares Inventory's definition and documents before and after. [PostgreSQL acceptance test](../OpenKern.Tests/ActiveMigrationTests.cs)

To reproduce it through the API, start with version 1 of the issue workspace and an issue in `inReview`. Use an access token with the sample `issue-admins` and `issue-editors` groups to see both configuration and document diagnostics. Each path below is relative to `/api/workspaces/{issueWorkspaceId}`.

1. Copy the active definition. Replace the state key `inReview` with `awaitingApproval`, give it the label `Awaiting Approval`, and update `review.to`, `resume.from`, and the Resolution field’s `editStates` to use the new key. POST the complete JSON definition to `/proposals?baseVersion=1`. Save the returned `proposalId`. A display-label edit alone keeps the state ID and needs no mapping.
2. GET `/proposals/{proposalId}`. Expect `ready: false`. A reviewer who may read the issue sees its ID and a `state_mapping_required` diagnostic. A configuration-only reviewer sees the blocked status with an empty diagnostics list. Current field permissions also apply to failed validation rules. [Disclosure rules](specs/access.md#migration-preview-access)
3. Use the quoted `revision` from the last preview as `If-Match`. PUT `{"mappings":[{"typeId":"issue","from":"inReview","to":"awaitingApproval"}]}` to `/proposals/{proposalId}/mappings`. GET the proposal again. It reports `ready: true` once every active document passes. The issue is still in `inReview` under version 1.
4. With the new preview’s quoted `revision` in `If-Match`, POST `{}` to `/proposals/{proposalId}/apply` to use the saved mappings. Apply rechecks the live data and permissions. Success returns `activeVersion: 2`. GET the issue and its history to see the same ID and number, its new state, and one migration revision. Earlier revisions still show `inReview`. In the inventory workspace, the definition stays at version 1 and the stock quantity and stocktake state retain their original values.

Staging and changing mappings require `editDefinition`, preview requires `readDefinition`, and apply requires `applyMigration`. Multiple proposals may share a base. Independent changes merge when the live version advances. A conflicting proposal stays pending and can be replaced with `PUT /proposals/{proposalId}` against the current definition.

### Grant access to one issue

The [shipped Issue definition](../examples/issue-tracker.json) gives no role the workspace action `manageDocumentGrants`. Before trying this example, explicitly add the action to a trusted role in a test definition and activate it. The [reference tests](../OpenKern.Tests/MultipleReferenceTests.cs) grant it to their test administrator.

With that action, PUT `{"issuer":"<trusted issuer>","subject":"<reviewer subject>"}` to `/documents/{id}/read-grants`. DELETE with the same body revokes that grant. Document field restrictions continue to apply.

For a handover of the last admin binding, configure `Administration__HumanClaim` and `Administration__HumanValue` with the installation's trusted OIDC marker for a person. A replacement administrator must sign in with mapped claims so the kernel can verify the handover.

## Archive and restore an issue through a state rename

Run `dotnet test OpenKern.Tests --filter FullyQualifiedName~ArchiveInReviewSurvivesTheStateMigrationUntilAnAuthorizedRestore` for the PostgreSQL walkthrough. It archives one issue and leaves a second issue active in the same review state. [Acceptance test](../OpenKern.Tests/ArchiveRestoreTests.cs)

| Step | Request or observation |
| --- | --- |
| Archive | With the sample `issue-editors` group, POST `{"expectedRevision":3}` to `/api/workspaces/{w}/documents/{id}/archive`. The issue reaches revision 4. A document read now includes `archived: true`, state ID `inReview`, the label *In Review*, and the field labels and values captured at archival. |
| Rename the state | Stage and apply the review-state migration above. The active issue moves to `awaitingApproval`. The archived issue still reads as *In Review* at revision 4. Its snapshot and history survive a host restart. |
| Restore | With the `issue-restorers` group, POST `{"expectedRevision":4,"state":"awaitingApproval"}` to `/api/workspaces/{w}/documents/{id}/restore`. If the live definition also requires a missing Resolution, include `"fields":{"resolution":"Ready for approval"}` and use a caller who also has `issue-editors`. |
| Verify | GET the issue, its `/history`, and `/revisions/4`. The restored issue is active at revision 5. The restore entry records the effective actor, both states, and any field corrections. Revision 4 retains its original snapshot. |

Archiving and restoring have separate document actions. Restore authorizes the choice of a valid live state. Omitting `state` reuses the captured state if it is still valid. Supplying field corrections also requires edit permission on those fields. A failed restore leaves the archive available for another attempt. Both commands support `expectedRevision` and the `Idempotency-Key` header. Current document, field, and history permissions govern every read.

The default uniqueness rules reserve archived values. Set `uniqueActiveOnly: true` on a document type to release its reservations at archival and reacquire them on restore. A conflicting restore returns `409 unique_conflict`. Existing links to an archived document persist. A new link requires an active target.

## Retire and purge issue Resolution

Start with the issue-tracker example. Set Resolution on two issues, change it on one, and archive the other. The following requests are relative to `/api/workspaces/{issueWorkspaceId}`.

| Step | Request and expected result |
| --- | --- |
| Retire | Copy the live definition. Remove `documentTypes.issue.fields.resolution` and remove `resolution` from the Close transition’s `requiredFields`. POST the definition to `/proposals`. GET the proposal and look for `{"typeId":"issue","fieldId":"resolution"}` in `retiringFields`. Apply it when ready. Active issues now omit Resolution. Its field ID stays reserved. |
| Check current access | Read the archive and the edited issue’s earlier revision as an `issue-services` caller. Both still show Resolution. With `manageRoles`, PUT `{"readRoles":["editor"]}` to `/retired-fields/issue/resolution/access`. Repeat the reads with the same service token. The value, label and change entry are hidden. A caller in `issue-editors` can still read them. |
| Request erasure | In `issue-purge-requesters`, POST `{"typeId":"issue","fieldId":"resolution"}` to `/field-purges`. Save the returned `purgeId`. The pending request leaves the stored values available under their current policy. |
| Execute | In `issue-purge-executors`, POST to `/field-purges/{purgeId}/execute`. The receipt records the effective requester, executor and timestamps. Retrying returns the same receipt. One caller may hold both permissions. |
| Verify | Re-read the archive and revisions as the editor. They omit Resolution. In `issue-audit-readers`, GET `/history` to see the retirement, policy change, request and execution, including the field ID and the linked proposal or purge request. |

Execution removes Resolution from issue records, archives, revision history and staged workflow data in this workspace. A fixed backfill literal can survive in proposal configuration even when the applied proposal API shows `null`. See [purge scope and retained data](specs/history.md#retirement-and-erasure) for pending checks, decline messages, audit metadata and copies outside the live database.

Run `dotnet test OpenKern.Tests --filter "FullyQualifiedName~RetiringResolution|FullyQualifiedName~ResolutionPurge|FullyQualifiedName~RetiredReference|FullyQualifiedName~RetirementUpgrade|FullyQualifiedName~FixedBackfillIsMasked"` to exercise the HTTP API and inspect the persisted rows on PostgreSQL. [Retirement tests](../OpenKern.Tests/FieldRetirementTests.cs) · [Purge tests](../OpenKern.Tests/FieldPurgeTests.cs)

## Redact an archived issue and delete its project

Use the shipped issue tracker and paths relative to `/api/workspaces/{workspaceId}`. Its optional `issue.project` reference sets `"onTargetDelete":"preserve"`. Projects use the `PRJ-` number prefix.

| Step | Request and expected result |
| --- | --- |
| Create the link | As an `issue-editors` caller, POST a `project` with a `name` to `/documents`. Create an `issue` with a title, a resolution, and the returned project UUID in `fields.project`. PATCH the issue to change its resolution. |
| Archive | POST `{"expectedRevision":2}` to `/documents/{issueId}/archive` and `{"expectedRevision":1}` to `/documents/{projectId}/archive`. |
| Redact Resolution | With `issue-redactors`, POST `{"fieldId":"resolution","expectedRevision":3}` to `/documents/{issueId}/redact`. The issue stays archived at revision 4. As the editor, read its archive and `/revisions/2`. Both omit Resolution, including the old and new values. Other issues retain their resolutions. |
| Delete the project | With `issue-deleters`, POST `{"expectedRevision":2}` to `/documents/{projectId}/delete`. Its document and revision endpoints now return `404`, and its issued number stays reserved. As the editor, read the issue again. `fields.project` still holds the original UUID, and `deletedReferences` includes `"project"`. A reader without access to the project sees neither. |
| Verify the actions | With `issue-audit-readers`, GET `/history`. The `archived_field_redacted` and `archived_document_deleted` entries identify the records, their numbers, actors, and times. The redaction also identifies the field. Both commands support the `Idempotency-Key` header for safe retries. |

A reference defaults to `"onTargetDelete":"block"`. A current link on an active or archived record then prevents deletion, including a link retained in a retired field. A link found only in an earlier revision permits deletion. An authorized reader can see which end of an old/new field change pointed to a deleted target. Record erasure applies to the kernel’s live PostgreSQL data. Backups and copies already received by external systems follow their own retention policies.

Run `dotnet test OpenKern.Tests --filter FullyQualifiedName~ArchivedIssueRedactionAndProjectDeletionSurviveRestart` to exercise the scenario through HTTP and check the persisted records before and after a host restart. [PostgreSQL acceptance test](../OpenKern.Tests/ArchivedRecordErasureTests.cs)
