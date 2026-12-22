# PostgreSQL text limits for review

**Draft.** No application limit, EF migration or database change is active. The proposed limits cover 62 text columns in 18 tables. Two other properties flagged by Rider hold protected data and structured JSON. Keep those mappings unchanged.

The decision is whether to reject longer inputs at the application boundary. The current [workspace schema](../../OpenKern/wwwroot/schemas/workspace-definition.schema.json) accepts longer IDs and labels. These numbers are proposed compatibility limits, with no measured performance gain assumed.

## Proposed limits

Count Unicode scalar values with PostgreSQL `char_length` and .NET `EnumerateRunes()`. Keep values case-sensitive and preserve whitespace and existing nullability. Never truncate or normalize identifiers.

| Stored values | Maximum characters | Reason |
| --- | ---: | --- |
| Issuer and subject, including creators, actors, targets, requesters, executors and cancellers | 256 each | Keep the same identity across grants, receipts, pending work and history. Verify real issuer URLs, URNs and subject formats with each provider before adoption. |
| Type, target type, field, role, state and transition IDs | 128 | Keep one limit for definition keys and all references, including retired fields and archived records. |
| Destination names and target profiles | 256 | Allow qualified integration names. Apply the same name limit to bindings and delivery queues. |
| Document number prefix | 64 | Reserve space for a readable prefix. |
| Document number in all four tables | 83 | The [number allocator](../../OpenKern/Components/DocumentsAndRelationships/DocumentNumbers/DataAccess/DocumentNumbers.cs) appends up to 19 decimal digits to the prefix. |
| Archived state label and retired field label | 512 | Allow descriptive labels when a definition changes. |
| Workspace and document history actions | 64 | Allow room for compound actions such as `notification_retry_requested`. |
| Attempt status and retired field deletion policy | 32 and 16 | Cover the existing status vocabulary and the `block` and `preserve` policies. |
| Attempt reason | 4,096 | The [delivery worker](../../OpenKern/Components/WorkflowAndDelivery/Workflows/Business/DeliveryWorker.cs) already limits the entire receiver reply to 4,096 bytes. Keep that separate byte limit. |

Keep `workspace_destination_bindings.protected_connection` as `text`. Its size depends on the protected payload and encryption format. A future limit on service tokens belongs before protection. Keep `installation_theme.palette` as `jsonb`. The current endpoint limits requests to 64 KiB and validates individual token values.

## Inspect a restored database

The [review script](../../OpenKern/CrossCutting/Persistence/Proposals/ReviewTextLimits.sql) lists every column and generates the three migration phases from the same limits. Use a restored copy with schema through `20261210075102_ProposalFieldBackfills` in `public`. The audit scans all 18 tables in a read-only transaction. It reports lengths and counts without exposing stored values.

```sh
psql -X -d openkern_review -v show_ddl=1 -f OpenKern/CrossCutting/Persistence/Proposals/ReviewTextLimits.sql
```

Omit `-v show_ddl=1` for just the audit. The script prints the draft DDL for review and never executes it. Expect 62 rows. A blank `longest` means no non-null value was found. Any positive `over_limit` blocks rollout. Widen the proposal or agree on a separate compatibility plan. Preserve historical identities, numbers, audit records and request receipts.

The scalar audit cannot predict every future write. Check active and historical definitions, staged proposals, startup inputs, role and state arrays, pending field IDs, destination configuration and identity providers. Include a restore of an archived record and an activation of a pending proposal. Check composite indexes with real UTF-8 data. For example, the issuer, subject and role in one assignment can occupy up to 2,560 bytes before the workspace ID and index overhead.

## Deployment after approval

1. **Validate inputs first.** Split the portable schema's shared text rule by purpose. Apply limits to the relevant keys and references, including notification destinations. Check both shipped examples, the browser editor and server validation. Validate token claims before persisting identity evidence, and check role assignments, configured receivers, manual bindings and startup imports. Exercise exact-limit and one-over cases, including non-BMP characters, before retiring older writers.
2. **Add checks.** Keep PostgreSQL `text` and existing nullable columns. In a reviewed EF migration, register the named checks in the component mappings and model snapshot. Use the generated `ADD CONSTRAINT … NOT VALID` statements with a short lock timeout, then commit. New writes and updates must satisfy the checks immediately. This preserves the status column used by the [delivery trigger](../../OpenKern/CrossCutting/Persistence/Migrations/20261209090000_WorkflowDeliveryWakeups.cs) and partial indexes.
3. **Validate separately.** Recheck for conflicting rows. Run the generated `VALIDATE CONSTRAINT` statements after the first commit, scheduling large tables individually. Verify receipt replay, permission checks, numbering, archive and restore, and pending transition wakeups. A failed validation leaves the committed checks active for new writes.
4. **Roll back if necessary.** Drop only the 18 named checks using the generated reverse statements before rolling back validation in the application. No column conversion or data rewrite is required.

The draft uses checks to express the database policy. Rider may still flag unconstrained CLR strings. Recheck the inspections when adding matching EF length metadata and review the generated migration for unintended type changes.

## Rehearsal

On a disposable PostgreSQL 18.6 instance built from the current EF migrations, the audit detected a 257-character issuer. Validation failed on that existing row and a new 257-character subject was rejected. With a 256-character test issuer, the maximum-width Unicode role key and a pending transition with a 4,096-character reason were accepted. All 18 constraints validated and rolled back. This rehearsal used synthetic data. Each installation still needs its own compatibility check.
