# OpenKern v0.1.0-rc.1

This local release candidate includes the ASP.NET Core host and the optional Blazor WebAssembly client. The archive contains the source commit ID, these notes, the deployment guide in `host/RUN.md`, SQL, both example definitions, their schema and the software notices.

## Changes since 96bdf31

- Search issued numbers and configured readable text across the workspace or inside the current collection. Filters, counts, pagination and board lanes use the authorized results.
- Download all eligible rows of a published view as CSV, including its current search and sort direction. Import user-entered spreadsheet columns as text to preserve literal values.
- Add or remove one member of a multi-valued reference from a related list. Confirm a pending workflow cancellation when granted permission.
- Manage service connections and webhook tokens in Integrations. Delivery workers wake on PostgreSQL notifications and retain their scheduled recovery scan.
- Review field backfills, copy compatible values in migrations, assign data administration, and inspect workspace document schemas. The development walkthrough includes a workshop reservation example.
- Use .NET and ASP.NET Core 10.0.16. This updates the dependencies covered by [CVE-2026-128145](https://github.com/advisories/GHSA-jhxf-6qff-p2jg) and [CVE-2026-136568](https://github.com/advisories/GHSA-rqwp-67g9-2w53).

## Upgrade and verification

Update transition check receivers before upgrading the host. Return HTTP 200 with `{"accepted":true}` to approve or `{"accepted":false}` to decline. An empty response or HTTP 202 leaves the attempt pending for retry. Pending transitions with several checks may request earlier approvals again. Notification receivers can continue to acknowledge committed revisions with HTTP 204.

Update API clients to send the quoted preview revision in `If-Match` on all proposal changes and activations. Save state mappings before reviewing and applying them. For the first workflow on an existing type, map an explicit `"from":null` to its initial state. Review the archive diagnostics when removing states and use `historicalStates` to keep captured state IDs available to access policies.

CSV exports use the candidate IDs and order from the start of the download. The host checks current permissions and field values while streaming. Each export holds a PostgreSQL session and uses temporary storage for the ordered IDs.

Install ASP.NET Core 10.0.16 or a later 10.0 servicing patch. Stop the previous deployment and back up the database, receipt key, Data Protection key ring and configuration before applying `host/migrations.sql`. The script advances the previous browser release from 14 to 17 migrations, adding editable connections, workflow wakeups and proposal backfills. Follow the deployment guide for browser authentication, verification and rollback.

The Docker rehearsal uses synthetic data on one machine. Measure off-site restore time, failover orchestration and large CSV downloads on the intended infrastructure before production rollout. The browser prepares a file from the response stream and requires local space for the download.
