# Recover a workspace from a PostgreSQL backup

Run the following test with the .NET 10 SDK and Docker. It creates two disposable PostgreSQL 18.6 servers and stops the source before opening the restored application.

```sh
dotnet test OpenKern.Tests -c Release --filter FullyQualifiedName~LogicalBackupRestores
```

| Checkpoint | Acceptance condition |
| --- | --- |
| Before backup | Issue revision 2 has an acknowledged notification. A keyed transition commits revision 3 and returns success to the client. Its notification is still pending. |
| While taking the backup | An open repeatable-read transaction exports a PostgreSQL snapshot. `pg_dump --format=custom --snapshot` captures that snapshot while the source accepts 16 more edits. The source reaches revision 19. |
| After restore | `pg_restore --exit-on-error --single-transaction` loads the archive into the second server. A new host starts with delivery paused and the original receipt-signing secret. Replaying the same actor's transition with the original key returns exactly the earlier receipt. The document, revision history, definition, workspace audit, and delivery records match the snapshot. |
| After delivery resumes | The receiver gets revision 3 and reads its historical transition. Both notifications are acknowledged. The ID and acknowledgment timestamp for revision 2 match the original record. |

The controlled recovery point here is revision 3. The 16 later edits demonstrate the loss boundary of a logical backup. A production recovery objective that includes later commits requires a recovery mechanism covering those commits, such as archived PostgreSQL WAL. [Executable drill](../../OpenKern.Tests/DatabaseRestoreDrillTests.cs)

For physical recovery from a running standby, follow the [primary loss drill](postgres-failover.md). For recovery to a chosen point from an earlier base backup and archived WAL, follow the [point-in-time drill](point-in-time-recovery.md).

## Applying this drill to an installation

Restore into an empty database. Pause client writes and set `WorkflowDelivery__Enabled=false` during inspection. Keep the original deployment isolated from production receivers during cutover. Restore the installation’s OIDC settings, named destination bindings, credentials, and durable `DocumentWrites__ReceiptKey` from their configuration and secret stores. For edited service connections, restore the ASP.NET Core Data Protection keys and keep the original application content root across replicas. Verify that a saved connection resolves before enabling delivery. The complete database backup contains the workspace records, receipts, check state, and outbox.

Compare a known document and revision, its audit, and its pending and acknowledged delivery IDs with the recorded recovery point. A receiver may already have processed an event that the restored outbox sees as pending. Receivers can identify repeats of a retained notification by workspace, destination, document, and revision, and a repeated check by its check ID. A restored document can later reuse a discarded revision number for different content. Before reopening the installation, reconcile downstream effects and queued callbacks beyond the recovery point. [Example of a reused revision](point-in-time-recovery.md)

For data subject to erasure, reconcile any purges, redactions, deletions, and permission revocations performed after the backup before reopening reads or callbacks. The database backup and external systems each have their own retention policy. [Erasure and retention](../api-walkthrough.md#retire-and-purge-issue-resolution)
