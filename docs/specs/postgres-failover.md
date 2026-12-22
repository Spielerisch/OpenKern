# PostgreSQL primary loss during writes

Run this acceptance test from the repository root with the .NET SDK and Docker running. It provisions disposable PostgreSQL 18.6 servers and an HTTP webhook receiver on loopback.

```bash
dotnet test OpenKern.Tests --filter FullyQualifiedName~SynchronousStandbySurvivesPrimaryLossDuringSustainedAuthenticatedWrites
```

## What the test does

1. Migrate a primary and start a physical standby from its base backup. Before accepting the workload, require an active synchronous replication connection and `synchronous_commit=remote_apply`. Point one OpenKern application at both servers with Npgsql's `read-write` target.
2. Activate the issue definition and enable creation notifications. Deliver the first notification, then pause delivery so pending work accumulates. Discard one committed create response to exercise a client that must recover a receipt by request ID.
3. Run three authenticated writers in the first workspace. Each creates and edits eight issues before cutover. Each then edits a different document locked by a test session on the primary. Verify all three requests are blocked in PostgreSQL and take a consistent snapshot of their workspace. A fourth writer in another workspace continues editing an unlocked document. Wait for three further successful commits from that writer and its next submitted edit.
4. Kill the primary and verify exit status 137. Keep the application and HTTP clients running. Observe a failed request from each writer and compare the first workspace on the unpromoted replica with the source snapshot. For the free-running writer, reconcile its acknowledged edits and determine whether its in-flight edit reached the standby. Manually promote the replica and verify its new timeline and writable status. Each writer retries its interrupted edit with the original request ID and body. The three writers in the first workspace each create and edit eight more issues. The fourth continues for at least three further acknowledgments.
5. Recover the discarded receipt and replay all 104 keyed operations in the first workspace. Match all 53 documents to their original titles and edits, actors, audit revisions, receipt identities, assigned numbers, and creation notifications. Read each issue and its history over the API. Compare the fourth writer's entire history with its client-side journal and replay its keys. Verify the replays leave both workspace snapshots unchanged, including workspace audit.
6. Resume delivery on the promoted server. Receive a revision-1 webhook for each of the 52 pending documents and verify its stored acknowledgment. The original acknowledgment, business records, receipts, and audit history must remain identical.

This drill covers a single, fenced primary loss with synchronous replication. Promotion is invoked by the test. Election, asynchronous replication lag, rebuilding a replacement replica and production recovery-time objectives need separate deployment-level tests.
