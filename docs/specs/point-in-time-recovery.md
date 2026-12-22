# Recover to a named PostgreSQL restore point

Run the drill from the repository root with Docker and the .NET 10 SDK. It uses disposable PostgreSQL 18.6 servers, a physical base backup, and a WAL archive. The application writes use signed bearer tokens and its normal HTTP endpoints. [Executable drill](../../OpenKern.Tests/PointInTimeRecoveryTests.cs)

```sh
dotnet test OpenKern.Tests -c Release --filter FullyQualifiedName~PhysicalPointInTimeRecoveryRestores
```

| Point in the drill | Evidence |
| --- | --- |
| Physical backup | The issue is at revision 2. Its first notification has been processed by the external receiver and acknowledged in PostgreSQL. |
| Named restore point | A keyed review transition commits revision 3 while delivery is paused. Its notification is pending. Lukas grants a reader access. All three writes have receipts. These changes were committed after the base backup and require archived WAL to recover. |
| Later commits on the source | A keyed transition commits revision 4 and changes the title. A second issue is created and a second reader is granted access. The receiver processes revisions 3 and 4 and PostgreSQL records their acknowledgments. The archive includes these later commits. |
| Recovery and inspection | The source is stopped. A fresh server replays the archive to the named restore point and is promoted. A fresh host with delivery paused reads the issue, revisions, workspace history, assignments, definition and deliveries. Stored evidence matches the captured state. The first reader retains access. The later issue, grant, receipts, acknowledgment and revision 4 are absent. |
| Replays and delivery | Lukas replays the three original keys and gets the original responses without changing stored evidence. The receiver sees revision 3 again and acknowledges it without repeating its effect. The revision 2 acknowledgment stays intact. A fresh keyed edit can commit revision 4 on the recovered timeline and replay safely. |

The receiver's effect ledger stays outside the restored PostgreSQL database. Its destination belongs to one workspace, so it can safely acknowledge the repeated callback for the retained revision 3 by looking up the document ID and revision. Revision 4 illustrates the limit of that lookup. The receiver already processed the old timeline's “After target” transition. The recovered timeline later assigns the same document ID and revision to a different edit, “Committed after recovery.” Before enabling clients or delivery, identify old-timeline callbacks and downstream effects beyond the target, quarantine outstanding retries, and reconcile those effects with the restored data. Treating the document ID and revision as a permanent identity across divergent timelines could suppress a new event or fetch the wrong version.

The old source returned success for two keyed writes after the restore point. Their receipts disappeared at recovery. Reconcile client retries for those writes before accepting traffic, since the recovered kernel can execute a request whose key it no longer holds.

Use the installation's original receipt key, OIDC configuration, destination bindings and credentials. Keep reads and delivery closed while reconciling post-target erasures and permission revocations. The local archive exercises the recovery procedure for one named point. Archive retention, off-site availability and recovery time objectives depend on the deployment. [Recovery checklist](database-restore-drill.md#applying-this-drill-to-an-installation) · [PostgreSQL point-in-time recovery](https://www.postgresql.org/docs/18/continuous-archiving.html)
