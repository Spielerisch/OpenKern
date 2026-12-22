# Documents and relationships

**Owners.** Documents owns current reads and writes, including values on the owning side of a link. DocumentNumbers reserves issued numbers. DocumentValidation checks proposed values against the selected definition. RelationshipRules decides link eligibility and deletion policy. Relationships derives forward and reverse reads. [Architecture](../architecture.md#documents-and-relationships)

## Saving a document

A write identifies its workspace, document or type, proposed values, and optionally an `expectedRevision` and a UUID `Idempotency-Key` header. Evaluate the effective actor’s permissions and the complete proposed document before committing. A successful change records its revision, history, request receipt when requested, and any configured outbox entry in one transaction. A rejected write commits none of these effects.

The current API accepts quantities that can be represented exactly by a .NET decimal. It returns `422 invalid_field` for a quantity that would lose precision. Dates use `YYYY-MM-DD`, references use document UUIDs, and setting an optional field to JSON `null` clears its value.

A document type can use `"fieldRules":[{"field":"endDate","operator":"greaterThan","otherField":"startDate"}]`. Both fields must be dates or both must be quantities. Supported operators are `greaterThan`, `greaterThanOrEqual`, `lessThan`, and `lessThanOrEqual`. A missing operand skips the comparison, so use the field’s `required` flag when both must be set. Validation compares the complete proposed record on create, edit, transition, and restore. Migration review applies the same rule to active documents and discloses a failure only when the reviewer can read the document and both operands. [PostgreSQL comparison scenario](../../OpenKern.Tests/FieldComparisonTests.cs)

| Given | When | Expected result |
| --- | --- | --- |
| A type defines text, Boolean, quantity, date, or reference fields. End must follow Start. | A caller submits a new Start and End together. | Validate the pair of proposed dates. An invalid pair returns a field-level validation problem. A transition may impose additional requirements, such as Resolution on *Close*. |
| A type uses a number prefix and sequence. Its last issued number is ISS-42. | Change the prefix to BUG- and create the next document with no intervening allocations. | Issue BUG-43. ISS-42 still identifies the original document for authorized lookups. Numbers are immutable and unique throughout the workspace, and deletion keeps a number reserved. |
| A populated field, its document type, or a transaction is relabelled. | Read the document or an earlier transition revision. | The stable IDs still identify the same field, type, and transaction. The document keeps its identity and field value. |

Each type advances its own sequence. If Issues switches to the project prefix and issues PRJ-4, Projects can still issue PRJ-2 after PRJ-1. It skips PRJ-4 when it reaches that number. Deleted records continue to reserve their numbers. A transition that depends on a missing field identifies the field only when its caller can read both the document and the field. Other callers receive a generic validation error. [PostgreSQL write scenarios](../../OpenKern.Tests/DocumentWriteBoundaryTests.cs)

On restore, the selected destination state governs corrections. If restoration fails, a validation message can name a required field or a comparison only when the caller can see its inputs in the archive and the selected state.

## Concurrent writes and retries

- **Unique stock record.** Race two creates for Stock with Warehouse = West and Product = Pencil. Exactly one commits. The other reports a uniqueness conflict. The same combination is available in a different workspace. An optional unique field can be blank on multiple documents. A compound rule applies when all of its fields are set.
- **Stale editor.** Two editors read revision 7. The first changes the quantity with expected revision 7 and commits. Reject the second edit carrying expected revision 7, preserving the first editor’s value.
- **Lost response.** A service writes with a request ID, the commit succeeds, and the response is lost. When it repeats the same write, return the original result, including the committed revision. History and notification counts show one committed operation. Keep the metadata-only receipt for the workspace lifetime, scoped to the workspace and the actor’s issuer and subject. Check current workspace access before replay. Reusing that key with a different operation, target, expected revision, or payload returns `409 request_id_reused`. Business values remain subject to current read permissions.

## Links and reverse reads

Define a one-to-many or many-to-many relationship once, as a field on its owning document. Changing the relationship from either side requires edit permission on that field. Adding a target also requires current read access to the new target.

Use `multiple: true` on a reference field to store a set of distinct target UUIDs. On creation, a caller can supply individually readable, eligible targets. On an existing document, supplying the field in a PATCH, transition or restore correction replaces the **entire set**. This includes an unchanged array and the two ways to clear an optional set, `[]` and `null`. Omitting the field preserves all memberships.

Replacement requires unrestricted read access to the target type in addition to the usual edit rights. Check `fieldSchema[].canReplaceSet` and `capabilities.editableFields` on the active owner. For restore, use `correctionFields` from the restore form for the selected destination state. Individual grants, conditional reads alone and state-limited reads remain restricted even when every member is visible or the set is empty. Showing restricted IDs grants no extra rights. The server rechecks current access on every new command. If the submitter supplied a replacement and loses that authority before final acceptance, the checked transition is cancelled with `permission_revoked`.

**Client compatibility.** Clients that send back a projected set may now receive `403 forbidden` for the whole command. Send only intended changes. For example, if an issue has a multiple reference named `projects` and the editor sees only Project A, PATCH `{"expectedRevision":7,"fields":{"title":"Updated"}}` to change the title. To remove A, POST `{"ownerType":"issue","field":"projects","documentId":"00000000-0000-0000-0000-000000000001","expectedRevision":8}` to `/documents/{A}/incoming/remove` under the workspace URL, substituting the issue UUID and the revision returned by PATCH. Use `/incoming/add` on the target to add one link or `/incoming/move` on the source with `newTargetId` to move it. These operations preserve unrelated links, including hidden ones. [Replacement tests](../../OpenKern.Tests/ReferenceReplacementTests.cs)

The same revision and request-key rules as edits apply. `eligibleStates` lists target workflow states that accept new links. Existing members can remain after a target changes state or enters the archive.

For a multiple reference, `GET /documents/{targetId}/incoming/relationships` exposes `canAdd` when the target and grants permit linking. Supply `candidates=true` to the incoming list to page through readable active owners missing this target. An optional `text` narrows the list by configured fields and issued number. The row’s `canChangeMembership` reflects edit permissions and pending state. Confirming a link or removal uses the owner revision and a fresh request key. An uncertain retry keeps that key. A stale revision refreshes the list for review.

By default, reads omit inaccessible targets from a scalar field or its displayed list. With `showRestrictedIds: true`, the response keeps those IDs and names them in `restrictedReferences` by field. Target names and states still require read access. `deletedReferenceIds` identifies individual visible deleted targets in a list. Historical changes report restricted and deleted IDs for each side. These markers use current permissions. [PostgreSQL multiple-link scenario](../../OpenKern.Tests/MultipleReferenceTests.cs)

For a single-valued reference, GET `/api/workspaces/{workspaceId}/documents/{targetId}/incoming?ownerType={typeId}&field={fieldId}`. The target may be active or archived. The API returns active owners in document ID order. It checks current read access to the target and reference field, then limits the rows and total to documents the caller can read. An unreadable target or field yields `403`. The response contains `items` and `total`. An optional nonnegative `offset` and a `limit` of 1–100 select the page. The default page size is 50.

POST `/api/workspaces/{workspaceId}/documents/{targetId}/incoming/move` with `ownerType`, `field`, `documentId`, `newTargetId`, and an optional `expectedRevision`. The caller must be able to read the owner and both targets and edit the owning field. A move from a stale list returns `409 relationship_changed` when the owner’s reference has changed. A supplied revision mismatch returns `409 stale_revision`. A successful move creates one ordinary edit revision. Its actor-scoped retry key covers the source list and the requested change. [API walkthrough](../api-walkthrough.md#open-a-project-and-move-an-issue)

| Given | When | Expected result |
| --- | --- | --- |
| An issue references Project A. | An authorized editor moves it to Project B via a reverse list. | Update the owning issue field. A’s and B’s reverse lists reflect that single write. Reject the change if B belongs to a different workspace or the editor cannot read B. |
| New links require an active target in an eligible workflow state. | A linked target moves to an ineligible state or is archived. | Keep the existing link and reject new links to that target. Target eligibility uses state and archival status. |
| A caller can read the reference field but cannot read its target. | The caller reads the field. | Hide the reference by default. With restricted-ID display enabled, return only the target ID and an *access restricted* marker. Reverse reads also enforce visibility. |
| An archived target is referenced. | An authorized caller requests deletion. | Under a blocking relationship, reject deletion. Under a preserving relationship, retain the target ID with a *deleted* marker on the link. |

Set the owning reference field’s `onTargetDelete` to `preserve` to allow deletion while it is linked. The default is `block`. A blocking link on a current record, including an archive, yields `409 deletion_blocked`. Superseded revisions remain readable under current permissions. The API keeps the UUID in `fields` and names visible deleted links in `deletedReferences`. A visible change entry can also carry `oldTargetDeleted` or `newTargetDeleted`. New links require a live eligible target. [Issue tracker example](../../examples/issue-tracker.json)
