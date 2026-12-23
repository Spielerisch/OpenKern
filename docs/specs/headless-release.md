# Run the two headless applications

From a fresh checkout, install the .NET 10 SDK selected by `global.json` and start Docker. Run these commands from the repository root.

```sh
dotnet restore OpenKern.slnx
dotnet test OpenKern.Tests --no-restore --configuration Release --filter FullyQualifiedName~HeadlessReleaseRunsBothShippedApplicationsAfterRestart
```

The test imports both shipped definitions into one host, applies the database migrations in a disposable PostgreSQL instance, and uses signed bearer tokens and local HTTP receivers. It restarts the host against the same database and exercises both applications with fresh sessions. [Executable walkthrough](../../OpenKern.Tests/HeadlessReleaseTests.cs) · [Issue tracker](../../examples/issue-tracker.json) · [Inventory](../../examples/inventory.json)

To build the framework-dependent distribution from source, run these commands from the repository root with the EF Core 10 CLI installed.

```sh
dotnet publish OpenKern --configuration Release --no-restore -p:ContinuousIntegrationBuild=true -p:UseAppHost=false -o OpenKern/bin/Release/headless/publish
dotnet ef migrations script --idempotent --project OpenKern --configuration Release --no-build --output OpenKern/bin/Release/headless/publish/migrations.sql
```

The publish directory contains both portable definitions in `examples/`, their matching schema in `wwwroot/schemas/`, and the deployment instructions in `RUN.md`. Follow those instructions to apply the SQL, configure PostgreSQL and OIDC, and activate both examples. [Run the release bundle](run-headless.md)

To package the browser and host from a selected commit and verify a populated upgrade and recovery in local Docker, follow the [staging release rehearsal](staging-release.md).

## Recovery and security checks

The PostgreSQL drills compare documents, audit history, idempotency receipts, and pending webhooks across three recovery paths.

| Recovery path | What to verify |
| --- | --- |
| [Logical backup](database-restore-drill.md) | Restore the snapshot to another server while writes continue beyond the backup boundary. |
| [Primary loss during writes](postgres-failover.md) | Kill the primary, inspect its synchronous standby, promote it, then retry interrupted API writes and resume delivery. |
| [Point-in-time recovery](point-in-time-recovery.md) | Start with a physical base backup and replay archived WAL to an exact named point. Verify the retained writes and the exclusion of later commits. |

Both physical recovery paths also exercise a workflow approval that was pending at the cut. The recovered document remains at its original revision until the receiver answers the original check. Approval commits one audited transition and enqueues its notification. [Pending check recovery tests](../../OpenKern.Tests/PendingCheckRecoveryTests.cs)

Run all four physical recovery cases together with Docker running.

```sh
dotnet test OpenKern.Tests -c Release --filter 'FullyQualifiedName~SynchronousStandbySurvivesPrimaryLoss|FullyQualifiedName~PhysicalPointInTimeRecoveryRestores|FullyQualifiedName~PhysicalRecoveryCompletes'
```

A separate exercise runs the published host against a live Keycloak realm over HTTPS to observe signing-key rotation and retirement on running and newly started hosts. [OIDC rotation](oidc-rotation.md)

Two independent automated source reviews examined authorization and webhook delivery. They covered workspace isolation, current field and document access, migration diagnostics, administrator recovery, receiver identity, and acceptance of delayed replies. The release includes regression cases for the following findings.

| Boundary | Verified behavior |
| --- | --- |
| Webhook transport | Remote destinations must use HTTPS for both checks and notifications. Loopback HTTP remains available for local receivers. [Receiver policy tests](../../OpenKern.Tests/WebhookReceiverPolicyTests.cs) |
| Receiver replacement | An in-flight response from a changed receiver cannot approve, decline, or acknowledge work for its replacement. Outstanding multi-check transitions revalidate earlier approvals before committing. [Receiver policy tests](../../OpenKern.Tests/WebhookReceiverPolicyTests.cs) |
| Issuer replacement | An original submitter from a former trusted issuer cannot commit a pending transition. Temporary discovery failure leaves the attempt pending for retry. [Issuer change tests](../../OpenKern.Tests/PendingIssuerTests.cs) |
| Direct document grants | A grant or revocation with an invalid subject receives a client error and preserves the existing grant and audit history. [Document policy tests](../../OpenKern.Tests/DocumentPolicyTests.cs) |

The database drills run on one Docker host. Deployment-specific failover orchestration, off-site backup recovery times, and export throughput at production volumes still need measurements on the target infrastructure.

## Import both workspaces

1. POST each example unchanged to `/api/workspaces` with the installation creation permission. Keep the two workspace IDs and proposal IDs from the responses.
2. GET each workspace’s `/proposals/{proposalId}`. The proposal lists its missing destinations. Configure `issue-review` with a check URL and the technical user’s `ReceiverSubject`, `issue-reporting` with a notification URL, and `inventory-service` with the inventory notification URL. The receiver URLs are installation settings scoped to their workspace IDs.
3. Review both previews. When each returns `ready: true` and `canApply: true`, POST `{}` to `/proposals/{proposalId}/apply` with that preview’s quoted `revision` in `If-Match`. Reopen the preview on `412 proposal_changed`. Each workspace reaches version 1. Keep the database and destination settings across the host restart. [Host setup and import](../api-walkthrough.md#import-through-the-api)

## Follow one issue to closure

Create a Project named **Customer portal** and two issues referencing its ID. Assign **Repair login** to subject `lukas` and **Update help** to `mira`. Use the `issue-editors` group for these writes. The following requests are relative to `/api/workspaces/{issueWorkspaceId}`.

| Actor | Action | Expected result |
| --- | --- | --- |
| Lukas with `issue-editors` | Open `/documents/{projectId}`, then GET its `/incoming?ownerType=issue&field=project` | The project shows both linked issue IDs. |
| Lukas with `issue-assignees` | GET `/views/run?viewId=myOpenIssues` | One open issue, **Repair login**. |
| Lukas with `issue-editors` | POST `{"expectedRevision":1}` to the issue’s `/transitions/start`. POST `{"expectedRevision":2,"fields":{"resolution":"Repaired the session"}}` to `/transitions/close`. | Close returns `202` with an attempt ID. The issue stays in `inProgress` pending the receiver's decision. |
| Assigned checker with `issue-services` | Receive the HTTP check, GET `/checks/{checkId}` with the checker’s own token, then answer the callback with HTTP 200 and `{"accepted":true}` | The checker can inspect the proposed Resolution. Acceptance commits Close and queues the revision notification. |
| Reporting reader with `issue-services` | GET `/documents/{documentId}/revisions/{revision}` from the notification | The history identifies Lukas, Close, the destination state `done` and the committed Resolution. **Repair login** leaves both open views. |

## Reconcile one count

Create Warehouse **West** and Product **Pencil**. Create Stock with those two target IDs and `quantity: 12`. Create a Stocktake referencing that stock ID with `count: 10`. The fixture uses `inventory-counters` for creation and approval. The following requests are relative to `/api/workspaces/{inventoryWorkspaceId}`.

1. Submit and approve the stocktake using `/transitions/submit` at revision 1 and `/transitions/approve` at revision 2. Approval queues a notification for stocktake revision 3. Stock still reads 12.
2. The external inventory service receives `documentId` and `revision`. With its own `inventory-services` token, GET that exact revision, verify `transactionId: approve`, and read the approved count and stock ID.
3. Read the current stock revision and PATCH the stock with `{"expectedRevision":1,"fields":{"quantity":10}}` and a UUID `Idempotency-Key`. The receiver owns the reconciliation decision. GET `/views/run?viewId=stockOnHand` as a counter and verify quantity 10. [Concurrent reconciliation and replay](../../OpenKern.Tests/InventoryReconciliationTests.cs)
