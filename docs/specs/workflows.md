# Workflows, external checks, and delivery

**Owners.** Workflows resolves a named transaction. TransitionAttempts owns staged edits and decisions. CheckDelivery sends pre-commit checks. NotificationDelivery delivers committed revisions. Destinations binds receiver names to endpoints, credential references, and receiver identities. Documents owns the state change. [Architecture](../architecture.md#workflow-and-delivery)

A type may omit a workflow. A configured workflow has exactly one starting state. Each transaction has one source and one destination. Resolve it by its stable identity, even when another transaction has the same endpoints. Check its permission and validations, and authorize each submitted field edit separately.

Submit a transaction by posting to the document’s `/transitions/{transition}` or `/transitions?transition={encodedId}`. The query form supports IDs containing path separators, such as `review/finance`. Both forms use the same request body, permission checks, and audit history.

## Closing an issue

Create an issue in *To Do* and start it to reach *In Progress*. Configure *Close* to require Resolution, an external check, and a notification.

| Action | Expected observation |
| --- | --- |
| A colleague with only the `issue-closers` claim may close but cannot edit Resolution. They submit *Close* while Resolution is empty, then try supplying a value themselves. | The first request fails validation and the second fails field authorization. After an authorized editor supplies Resolution, the colleague can submit *Close* without a field edit. |
| Lukas may close and edit Resolution. He submits *Close* with a valid Resolution. | Record a pending attempt and queue the check atomically. Document reads still show *In Progress* and the previous field values. Competing document edits are blocked. |
| The assigned receiver authenticates as a technical user and fetches the proposed values using its check ID. | Return only fields it can read. A different receiver cannot use that ID. The assigned receiver accepts or declines in its response to the check request. |
| The receiver returns HTTP 202 with any body, HTTP 204, or a successful response without a clear decision. | Keep the attempt pending and retry the same check ID. The document revision stays unchanged and no notification is queued. |
| All configured checks accept and the original submitter still has the required rights. | Commit Resolution and *Done* as one revision, release the lock, and enqueue the notification in that commit. History identifies *Close*, both states, the effective actor, and the field change. |
| While Lukas’s proposed Resolution is pending, he loses its edit permission. The final check accepts. | Re-evaluate Lukas’s transition and field-edit rights using live rules, assignments, direct grants, and his latest trusted claims known to the kernel. Cancel and record the reason, discard the proposed edit, release the lock, and queue no transition notification. Losing an unrelated permission still permits a valid transition. |
| A receiver is unavailable, or one of several explicitly declines. | Unavailability keeps the attempt pending for retry. A decline ends it and discards its edits. Return the caller-facing reason when provided, otherwise a generic decline. Restrict technical diagnostics to authorized operators. |
| On a separate attempt, an editor with `cancelTransition` cancels, or the configured deadline expires. A late acceptance arrives. | Release the lock, retain the original state and Resolution, and record cancellation or timeout in history. The late reply has no effect. |

For a final decision, return a 2xx response other than 202 with a JSON object of at most 4 KiB. Include exactly one boolean `accepted` property. Use `{"accepted":true}` to approve or `{"accepted":false,"reason":"Review the budget."}` to decline. A receiver that queues work can return 202 until its decision is ready. Return the same decision for repeated deliveries of that check ID.

The HTTP API exposes committed revisions in document history and pending or finished attempts in a separate audit list at `GET /api/workspaces/{workspaceId}/documents/{documentId}/attempts`. Listing attempts requires current document and history read permissions. The submitter can also poll an individual attempt while they retain document read access. A receiver’s caller-facing decline message is visible to the submitter. Other authorized history readers receive the generic decline reason.

A receiver reading a pending check sees preserved links under its current access. A deleted target it can read carries a deleted marker. A target visible only through the restricted-ID option carries a restricted marker. If any receiver declines with an empty or whitespace-only explanation, the submitter receives a generic reason. [PostgreSQL check tests](../../OpenKern.Tests/MultipleCheckTests.cs)

For a pending check, the kernel records the submitter’s verified issuer, subject, and the claims relevant to workspace role mappings. A later authenticated request can refresh this evidence even if the requested action is denied. When signed tokens share an issuance second, the kernel retains only the mapped claims they agree on. An older token cannot restore a lost claim. A newer issuance can establish a grant again. With no token issuance time, the kernel treats the observation as the oldest available evidence.

## Delivery after commit

Creation can queue a notification and runs no external checks. Transition notifications are configured per transaction. Registering destination endpoints or credentials requires a separate right from editing the workflow.

1. Deliver the document ID and committed revision. A receiver may acknowledge receipt, then fetch that exact revision after later edits using its own access token. Current document, field, and history permissions and subsequent purges govern the fetch.
2. Hold back revision 5 for the same document and destination while its revision 4 notification awaits acknowledgment. Retry revision 4. Other documents and destinations can proceed, and the document remains writable.
3. An authorized operator may skip the failed delivery to release revision 5. Record the operator, reason, destination, document, and revision. Report its outcome as skipped. An acknowledgment records receipt.

### Operate named destinations and failed notifications

Workspace definitions contain destination names. The installation can supply a direct binding in `Destinations:{workspaceId}:{name}`, including before the first activation. An active workspace can also select from its installation’s target profiles. Configure `DestinationTargets:{workspaceId}:{profile}:Endpoint` with an absolute HTTPS endpoint. HTTP is supported on loopback for local development. Set `ReceiverSubject` and, optionally, `ReceiverIssuer` for a receiver that fetches checks. Supply optional `BearerToken` through installation secret configuration. The same transport policy applies when the bearer token is omitted.

The **Integrations** page lets a connection manager edit service URLs, receiver identities and webhook bearer tokens in an active workspace. Grant the workspace action `manageDestinations` and configure the trusted installation claim with `ConnectionManagement:Claim` and `ConnectionManagement:Value`. For example, set them to `groups` and your identity provider’s integration-operator group. Without the installation claim, workspace destination managers can still select preconfigured target profiles.

OpenKern encrypts saved connections using ASP.NET Core Data Protection. Persist and back up the host’s key ring alongside database backups. Replicas need access to the same protected keys and application discriminator. With unavailable keys a customized destination stops resolving until a manager replaces or restores it. A token change affects outbound requests. Provision the matching token at the receiver as part of rotation.

The following paths are relative to `/api/workspaces/{workspaceId}`.

| Permission | Request | Result |
| --- | --- | --- |
| `manageDestinations` | PUT `/destinations` with `{"name":"issue-reporting","targetProfile":"accounting"}` | Binds the portable name to that workspace’s target profile. A later preview can use it. Changing the profile invalidates outstanding leases for that destination and requeues pending work. |
| `manageDestinations` | GET `/destinations` | Lists names, selected profile names and availability. Direct bindings and customized connections return a null profile. |
| `manageDestinations` and installation claim | GET `/destinations/connections` | Returns each effective URL, receiver identity, revision and whether a token is present. |
| Same | PUT `/destinations/connections` | Supply `name`, `expectedRevision`, `endpoint`, optional `receiverSubject` and `receiverIssuer`, and `tokenAction` (`keep`, `replace` or `remove`). Supply `token` only with `replace`. Use the revision from GET, including null for a new or unmodified direct binding. Changing a token-bearing URL requires `replace` or `remove`. |
| Same | POST `/destinations/connections/reset` | Supply `name` and `expectedRevision`. Restores the underlying direct binding or target profile. A custom-only name disappears. |
| `readDeliveries` | GET `/deliveries?failedOnly=true` | Lists unresolved failures. Omit `failedOnly` to include pending, acknowledged and skipped rows. Pass the previous page’s final `id` in `after` to continue past 100 rows. |
| `retryDeliveries` | POST `/deliveries/{id}/retry` with `{"reason":"Receiver restored"}` | Schedules an immediate retry of a failed notification. Automatic retries continue after failure. An active delivery attempt can finish first. |
| `skipDeliveries` | POST `/deliveries/{id}/skip` with `{"reason":"Reconciled by the operator"}` | Skips a previously failed notification and releases the next revision for that document and destination. Its acknowledgment timestamp stays empty. Late replies to invalidated leases have no effect. |

Use the issue example’s `issue-destination-managers`, `issue-delivery-readers`, `issue-delivery-retriers` and `issue-delivery-skippers` groups for those actions. A workspace auditor can read the operator identity, timestamp, destination and intervention reason from `GET /history`. For retries and skips the entry includes the document ID, delivery ID and revision. Workspace history records the destination name for a connection edit or reset. The endpoint and token are excluded from history and portable definitions. [Run the PostgreSQL operator and restart scenario](../../OpenKern.Tests/DeliveryOperationsTests.cs)

The reason is administrative text supplied by the operator. Use an operational explanation such as `Receiver restored`. Reading delivery status requires `readDeliveries`. Reading intervention reasons in workspace history requires `readWorkspaceHistory`.

## Reconciling a stocktake

Configure Stock without a workflow and Stocktake with *Draft → In Review → Approved*. A stock record shows 12 units and a stocktake counts 10. Approval commits the stocktake revision and queues its notification. At that point, reading Stock still returns 12.

The inventory service receives the ID and revision, reads the approved count as its technical user, and calculates an adjustment of −2. It updates Stock with an expected revision and request ID. A stale revision prevents an overwrite. Replaying the successful write returns its original result and Stock reads 10. The service coordinates the two documents through their APIs.

Run `dotnet test OpenKern.Tests --filter FullyQualifiedName~ExternalInventoryServiceReconciles` for the PostgreSQL walkthrough. Approval leaves Stock at 12. After restart the receiver fetches the approved count of 10 even though the live stocktake now reads 9. A concurrent update advances Stock to 13, so the service reads it again and recalculates the adjustment. Its successful keyed write sets Stock to 10 and survives a later restart and replay with one service-authored revision. [External reconciliation test](../../OpenKern.Tests/InventoryReconciliationTests.cs)

The [disposable demo](../browser-walkthrough.md#approve-a-stocktake) uses a separate receiver with a more conservative conflict policy. An intervening manual edit or move requires review. Its [tests](../../OpenKern.Tests/InventoryReceiverTests.cs) exercise lost replies, duplicate and out-of-order deliveries and stale writes.

## Change a receiver while delivery is pending

The worker checks the endpoint, receiver issuer and subject, and bearer credential again before recording the response. If any of them changed, a late reply releases the lease for delivery to the current receiver. Before committing a transition with several checks, OpenKern also rechecks earlier approvals against the effective settings. OpenKern requests approval again if the receiver evidence is missing or comes from an earlier release that accepted empty responses.

PostgreSQL generates a random key per workspace. Each partial approval stores an HMAC bound to its check, destination and receiver settings. When the installation configures `DocumentWrites:ReceiptKey`, it also protects that HMAC. Preserve the workspace database and configured key across host restarts and backups. A changed key requires fresh approvals for pending multi-check transitions. Without an installation key, keep the database and its backups within the same trust boundary as the webhook credentials.

Each worker uses the installation settings visible to that host. For a coordinated cutover across replicas, deploy a new, consistently configured profile to every worker, then select it through the workspace destination API. Binding changes invalidate outstanding leases and previous approvals on pending transitions in the same database transaction. [Receiver change and restart tests](../../OpenKern.Tests/WebhookReceiverPolicyTests.cs)
