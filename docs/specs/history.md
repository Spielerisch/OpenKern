# History, archive, and erasure

**Owners.** DocumentHistory owns revisions and field changes. DocumentArchives owns archival snapshots. ArchivedRecordErasure coordinates redaction or deletion of one archived record. RetiredFieldPurges owns workspace-wide purge requests. Documents serves reads and coordinates changes to current records. WorkspaceHistory owns the administrative audit trail. [Architecture](../architecture.md#documents-and-relationships)

## Reading a revision

Given a *Close* revision that changed Title and Resolution, make a later edit and then fetch the earlier revision by document ID and revision number. Return the values at *Close*, the transaction identity, source and destination states, effective actor, timestamp, and old and new field values. Apply permissions at the time of the fetch.

| Caller at read time | Expected result |
| --- | --- |
| May read the document and history, including Title and Resolution. | Show both changes and their values at the requested revision. |
| May read the document and history, but Resolution is hidden. | Show the Title change. Omit Resolution from the snapshot and its entire change entry, including the field name. |
| Lacks either document read or history permission. | Deny the revision read, including when the caller previously received a notification for it. |

## Archive and restore

1. **Capture.** An authorized caller archives an issue in *In Review*. Preserve the state, field names, and values as they appeared at archival. Ordinary edits and workflow transactions are rejected. Current permissions govern reads of the archive.
2. **Revalidate.** Replace *In Review* in the active definition. A caller with archive permission alone cannot restore. A caller with restore permission must supply a valid current state and any required corrections. Apply the corrections and restoration together. An unsuccessful restore preserves the archive.
3. **Check uniqueness.** Under the default uniqueness rule, an archived stock record still reserves its Warehouse + Product combination. Under an active-only rule, another active record can reuse the pair. Restoring the original then requires a valid, conflict-free pair.

The PostgreSQL acceptance test reads the archived issue and its active counterpart before and after a state migration. It compares the archive snapshot and database row versions, then verifies the restore audit entry and the original historical revision. Archiving during a pending workflow attempt returns `409 transition_pending`. The caller can retry after that attempt finishes or is cancelled. [Run the archive and restore walkthrough](../api-walkthrough.md#archive-and-restore-an-issue-through-a-state-rename)

## Retirement and erasure

| Operation | Acceptance scenario |
| --- | --- |
| Retire a field | Omit Salary from a proposed definition and apply it. Salary leaves active use. Its stable ID, access policy, archived values, and earlier history are retained. An authorized administrator can revise its restrictions. Audit that change. On the next historical read, a user who lost *Read salary* sees neither the value nor its change entry. |
| Redact an archived value | A caller with the explicit redaction right erases a value on one archived record. Verify both the archive and an earlier revision read. Both honor the erasure. The actor and time of redaction remain auditable. |
| Delete an archived record | Check deletion permission and relationship policy. On success, erase its contents and change history. A deletion entry retains its ID, reserved number, actor, and time. Apply the configured deleted-link behavior. |
| Purge a retired field | A request leaves the data in place. Execution requires a separate purge right, even for a definition editor or migration operator. One person may hold both rights. Execution removes business values for one workspace, document type and field ID. |

**What execution removes.** The purge removes the field from current documents, archive values and field labels, revision snapshots and old/new changes. Retirement already cancels pending transitions that explicitly edit the field. Purge cancels any remaining pending attempt carrying it, including an inherited value, discards the checks and clears the staged edits and proposed values. It replaces affected receiver decline text with `receiver_declined`. For older attempts without recorded input field IDs, this covers every decline on the scoped type.

**What remains.** The retired field ID stays reserved with its label, policy and purge time. Revision and attempt metadata, including outcomes and recorded input field IDs, can remain. The purge receipt and workspace history identify the operation, actors and times without storing the erased field value.

**Proposal configuration.** A fixed backfill saves a literal in the proposal. The applied proposal can still contain that literal in PostgreSQL after purge. Once the field leaves the live definition, the applied proposal API masks the value as `null` even for a reader who can still see it in earlier revisions. A pending proposal has its own access checks. Replacing its definition clears its saved rules. A copy rule stores the source field ID instead of a fixed literal. Purging the source leaves values copied into a different field outside the purge scope. Avoid sensitive fixed defaults if they must disappear with the document values. [Backfill and purge test](../../OpenKern.Tests/FieldPurgeTests.cs)

This is a logical change to live application data. Physical media, backups, PostgreSQL write-ahead logs (WAL), application logs, exports and downstream copies have separate retention policies.

In the headless API, `manageRoles` controls a retired field’s read policy. `requestFieldPurge` and `executeFieldPurge` control the two purge operations. `readWorkspaceHistory` grants access to the administrative entries. The issue-tracker example maps each purge action and audit access to its own OIDC group. [PostgreSQL walkthrough](../api-walkthrough.md#retire-and-purge-issue-resolution)

PUT `/api/workspaces/{workspaceId}/retired-fields/{typeId}/{fieldId}/access` accepts any combination of `readRoles`, `readStates` and `showRestrictedIds`. Omitted settings retain their current values. An empty roles or states list clears that restriction. The role IDs must exist in the active definition. State IDs may come from earlier versions of the same document type, so an administrator can allow an archived state that was subsequently removed. On a reference field, `{"showRestrictedIds":true}` lets eligible readers see the target ID marked restricted while target contents remain protected.

The next archived document or revision read uses the updated policy. Workspace history records the actor and the previous and resulting roles, states and restricted-ID setting. Repeating the same policy produces one change record. [Retired visibility acceptance test](../../OpenKern.Tests/RetiredFieldVisibilityAdministrationTests.cs)

To address a type or field whose ID contains a path separator, PUT the same policy to `/api/workspaces/{workspaceId}/retired-fields/access?typeId={encodedTypeId}&fieldId={encodedFieldId}`.

For a single archived document, `redactArchived` and `deleteArchived` are separate document-type permissions. Redaction accepts a live or retained field ID and erases its values from every revision and archive of that record. It also removes affected receiver decline text, releases affected uniqueness reservations, and writes an archived redaction revision. Deletion erases that record’s contents, revisions, workflow attempts and deliveries, releases its uniqueness reservations, and removes its direct read grants. The workspace audit and number reservation survive. Both commands recheck the current permission on keyed retries. [Archived issue and project walkthrough](../api-walkthrough.md#redact-an-archived-issue-and-delete-its-project)

After deletion, a keyed retry checks any current workflow-state restriction for the action against the state at the original operation. The receipt stores a keyed digest for this comparison. Older receipts can still be replayed when permission is independent of state. A state-restricted replay requires a matching digest. [PostgreSQL replay test](../../OpenKern.Tests/ErasureReceiptStateTests.cs)
