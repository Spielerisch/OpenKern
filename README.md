# OpenKern

OpenKern runs document-based business applications from versioned JSON definitions. The included [issue tracker](examples/issue-tracker.json) and [inventory application](examples/inventory.json) share one ASP.NET Core host and PostgreSQL database. Change a workflow, preview its effect on existing records and activate it while preserving document identity and history. Use the REST API, open the optional Blazor WebAssembly client or [connect an agent through MCP](docs/mcp.md).

**Developer preview** · [Quick start](#quick-start) · [Create an application](examples/README.md) · [Configuration](docs/configuration.md) · [Architecture](docs/architecture.md) · [Preview limits](#preview-limits)

![OpenKern running locally with the editor’s Open issues board. The first card is Add invoice reference to receipts in Billing.](docs/screenshots/open-issues.png)

## Quick start

Install .NET SDK 10.0.405 or a later stable 10.0.4xx patch and start Docker. Run this command from the repository root.

```sh
dotnet run --project tools/BoardWalkthrough --launch-profile Demo
```

The walkthrough starts disposable PostgreSQL and Keycloak containers and creates three workspaces. The first run may download packages and container images. Leave the settings files as they are.

Wait for **Demo ready**. Open [localhost:5194](http://localhost:5194), choose **Sign in** and enter `editor` with password `b`. Use the workspace name at the top of the sidebar to switch applications.

- **Project management** — Open **Issue → Open issues** to see the board above with 1,005 issues. [Try an approval and a decline](docs/browser-walkthrough.md#follow-a-pending-check).
- **Inventory** — [Approve a stocktake](docs/browser-walkthrough.md#approve-a-stocktake) and watch a separate service update Shipping labels in North warehouse from 180 to 175.
- **Workshop reservations** — [Book a drill](docs/browser-walkthrough.md#book-equipment) and see the booking desk reject an overlapping reservation.

All four [local demo accounts](docs/browser-walkthrough.md#demo-accounts) use password `b` across the three workspaces. Use `reader` for records and history, `editor` for edits and workflows, `workspace-admin` for workspace configuration and administration, or `admin` for installation settings and service connections.

With the demo running, [connect Codex](docs/mcp.md#try-it-with-codex) to find open issues and low stock under the same account permissions. The separate Model Context Protocol (MCP) server starts read-only. Document writes and proposal submission are separate opt-ins. Activation stays with a human reviewer.

Press **Ctrl+C** to stop the demo and dispose of the containers. Run the command again for fresh records. Use these development identities only in the local demo.

## Two applications in two minutes

Sign in as `editor` to try the same move in Project management and Inventory.

| Where | What to do | What to check |
| --- | --- | --- |
| Project management → Project → Billing | In the related Issue list, choose **Move…** next to **Add invoice reference to receipts**. Select **Customer portal** and choose **Move**. | **Open destination** shows the issue under its new project. |
| Inventory → Warehouse → North warehouse | Move **Packing sleeves** to **East warehouse**. | The move fails. East already has a stock record for this product and Inventory requires a unique warehouse and product pair. |
| Same stock record | Choose **Overflow warehouse** and move again. Select **Open destination**, open the stock record and choose **Revision history**. | The quantity is still 240. The history shows creation at revision 1 and one move at revision 2. The rejected move left no edit. |

Both applications call [the same move endpoint](docs/api-walkthrough.md#open-a-project-and-move-an-issue). The [relationship component](OpenKern/Components/DocumentsAndRelationships/Relationships/Business/IncomingRelationships.cs) asks Documents to update the owning record’s reference, either `issue.project` or `stock.warehouse`.

The demo [adds Issue fields](tools/BoardWalkthrough/SeedIssues.cs) and applies the same [demo roles](tools/BoardWalkthrough/DemoRoles.cs) to Project management and Inventory. The [headless acceptance test](OpenKern.Tests/HeadlessReleaseTests.cs) imports both shipped definitions unchanged and exercises them after a host restart.

## Create an application

Start with the [product catalog tutorial](examples/README.md). Define a Product with a unique SKU, give clerks permission to register products, and verify that a duplicate fails. The tutorial takes you from a complete JSON file through review and activation.

| What you want to change | Where it belongs |
| --- | --- |
| Fields, relationships, workflows, permissions and views | [Workspace definitions](examples/) and their [JSON schema](OpenKern/wwwroot/schemas/workspace-definition.schema.json) |
| PostgreSQL, authentication, installation permissions and receiver credentials | [Server configuration](docs/configuration.md#configure-the-api-host) |
| Public API address and browser sign-in | [Browser configuration](docs/configuration.md#connect-the-browser) |

Open the repository root in VS Code for [schema completion and validation](.vscode/settings.json). For AI-assisted authoring, give your coding agent the [application instructions and sample request](examples/AGENTS.md). The [root agent guide](AGENTS.md) covers changes to the kernel.

## How the kernel works

A workspace owns its active definition and its documents. Sign-in claims and direct grants determine which records, fields and actions a user can access. A proposal lets a reviewer inspect how a new definition affects existing records. For example, [rename a live workflow state](docs/api-walkthrough.md#migrate-the-review-state-in-a-live-workspace) and check that Inventory stays unchanged.

OpenKern commits document revisions and queued delivery events in the same transaction. When a stocktake reaches **Approved**, the demo’s [inventory service](tools/BoardWalkthrough/InventoryReceiver.cs) reads that exact revision and updates the linked Stock record under its own identity. [Build a receiver](docs/browser-walkthrough.md#watch-the-workshop-integrations) or inspect the [inventory retry and conflict tests](OpenKern.Tests/InventoryReceiverTests.cs).

[Component map](docs/architecture.md#component-ownership) · [Browser walkthrough](docs/browser-walkthrough.md) · [REST API walkthrough](docs/api-walkthrough.md) · [Requirements](docs/requirements.md) · [Behavior specifications](docs/specs/README.md) · [Roadmap](docs/roadmap.md)

## Build and test

Check the SDK selected by [global.json](global.json). With Docker running, run the two-application test or the full suite from the repository root.

```sh
dotnet --version
dotnet restore OpenKern.slnx
dotnet test OpenKern.Tests -c Release --no-restore --filter FullyQualifiedName~HeadlessReleaseRunsBothShippedApplicationsAfterRestart
dotnet test OpenKern.slnx -c Release --no-restore
```

Integration tests create isolated PostgreSQL databases. To check the shipped definitions without Docker, run `dotnet test OpenKern.Tests --filter 'FullyQualifiedName~WorkspaceSchemaTests|FullyQualifiedName~DefinitionValidatorTests'`. See the [headless walkthrough](docs/specs/headless-release.md) for the individual scenarios.

## Preview limits

- Removing any role requires both `manageRoles` and `assignRoles`, even for unassigned roles. [Role review](docs/specs/access.md#assign-and-review-workspace-roles)
- Administrator checks use the latest identity evidence OpenKern has observed. An external account lockout may take time to reach the kernel. [Access decisions](docs/specs/implementation-handoff.md#4-accepted-product-decisions)
- A lost acknowledgment can cause redelivery. Demo receivers keep state in memory. [Inventory](docs/browser-walkthrough.md#approve-a-stocktake) reconciles approvals only. Ordinary stock edits do not sync.
- A field purge can leave fixed backfill values in proposal configuration. Avoid sensitive literals and review [what survives a purge](docs/specs/history.md#retirement-and-erasure).
- A CSV stream can end early if permissions change. [Export behavior](docs/specs/queries.md#other-observable-behavior)
- Test database and key recovery on your own infrastructure before relying on an installation. [Deployment guide](docs/specs/run-headless.md) · [Restore drill](docs/specs/database-restore-drill.md)

## Contributing

See the [contribution guide](CONTRIBUTING.md) for setup, tests and AI-assisted development. Use the [security policy](SECURITY.md) for vulnerability reports. The [release notes](RELEASE-NOTES.md) describe the earlier local `v0.1.0-rc.1` candidate. [Upgrade rehearsal](docs/specs/staging-release.md)

## License

Johannes Spieler licenses OpenKern's code, documentation, and examples under the [MIT License](LICENSE). Third-party software and assets, including Lucide icons, retain their own [licenses and notices](THIRD-PARTY-NOTICES.txt).
