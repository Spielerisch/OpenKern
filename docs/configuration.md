# Configure OpenKern

The [local demo](../README.md#quick-start) works with the checked-in settings. BoardWalkthrough starts disposable PostgreSQL and Keycloak containers, supplies the browser settings and seeds three workspaces. [Choose a demo account](browser-walkthrough.md#demo-accounts) to try each permission level.

The [local Keycloak realm](../tools/BoardWalkthrough/Keycloak/openkern-realm.json) assigns `admin`, `workspace-admin`, `editor` and `reader` to the `admins`, `workspace-admins`, `editors` and `readers` groups respectively. The [demo roles](../tools/BoardWalkthrough/DemoRoles.cs) replace the permissions in the local copies of Issue tracker and Inventory. Workshop reservations defines its roles directly in JSON.

The [demo host](../tools/BoardWalkthrough/WalkthroughApi.cs) grants theme and connection management to `admins`. Both administrator groups map to the workspace role `admin`. Only the installation administrator belongs to `admins`. The `workspace-creators` group lets `admin` and the `bootstrap` service create workspaces. Each integration that calls the API uses its own Keycloak service account, a generated secret and a workspace role mapped to its `sub` claim.

| Demo workspace | Source and local connections |
| --- | --- |
| Project management | The `reviewer` client reads the proposed issue changes for a Close check. [Issue fields and permissions](../tools/BoardWalkthrough/SeedIssues.cs) |
| Inventory | The `inventory-service` client reads approved stocktakes and adjusts stock quantities. [Inventory permissions](../tools/BoardWalkthrough/SeedInventory.cs) · [Follow the stock update](browser-walkthrough.md#approve-a-stocktake) |
| Workshop reservations | The `workshop-booking` client checks availability and `workshop-calendar` reads confirmed bookings. [Workshop definition](../tools/BoardWalkthrough/Workshop/reservations.json) |

## Which JSON should I edit?

| I want to… | Start here | What belongs there |
| --- | --- | --- |
| Create an application or change its rules | [Workspace examples](../examples/README.md) | Document types, fields, workflows, roles, claim mappings, views and destination names |
| Run my own API | [Host appsettings.json](../OpenKern/appsettings.json) and server environment variables | Database, trusted issuer, API audience, installation permissions and receiver bindings |
| Connect a browser to my API | [Browser appsettings.json](../OpenKern.Client/wwwroot/appsettings.json) | Public API address and sign-in settings |

For example, the [issue tracker](../examples/issue-tracker.json) says **Close** needs a decision from `issue-review`. The host supplies the receiver URL for each workspace. You can move the same definition from a test installation to a live one without copying credentials.

## Configure the API host

For your own installation, [prepare the database](specs/run-headless.md#prepare-the-installation) and configure the host. This example shows the non-secret settings for an installation that lets members of a particular group create workspaces. Replace the sample values with claims and identifiers from your OpenID Connect (OIDC) provider.

```json
{
  "Authentication": {
    "Authority": "https://identity.example.org/realms/openkern",
    "Audience": "openkern-api"
  },
  "WorkspaceCreation": {
    "Claim": "groups",
    "Value": "workspace-creators"
  }
}
```

Server environment variables override the corresponding JSON keys. Use two underscores for each nesting level, so `Authentication__Authority` sets `Authentication:Authority`. Keep installation-specific values out of the checkout. The SDK excludes local settings such as `appsettings.Local.json` and `secrets.json` from publication. Treat everything under `wwwroot` as public and publish into an empty directory.

| Variable | What to supply |
| --- | --- |
| `ConnectionStrings__OpenKern` | An Npgsql connection string for the migrated PostgreSQL database. |
| `DocumentWrites__ReceiptKey` | At least 32 random bytes encoded as Base64. Generate once, store as a secret and reuse across restarts and replicas. Keyed writes return `503 receipt_key_unavailable` if the key is missing or invalid. |
| `Administration__HumanClaim` and `Administration__HumanValue` | The trusted marker for a human administrator. See [administrator handover](specs/access.md#administration-and-recovery). |

The creation claim permits creating a workspace. Each workspace definition separately maps claims to roles. Check that the intended administrators can sign in and have both `manageRoles` and `assignRoles`.

## Load an application

Choose how the installation receives its [workspace definition](../OpenKern/wwwroot/schemas/workspace-definition.schema.json).

- **API import.** POST the JSON to `/api/workspaces`. The response identifies the workspace and a pending proposal. Inspect the preview, resolve any missing bindings and explicitly apply the reviewed proposal. [Activate the two examples](specs/run-headless.md#activate-the-two-examples)
- **Startup provisioning.** Set `StartupProvisioning:Workspaces:{workspaceId}:DefinitionFile` using a stable UUID and an absolute path or a path relative to the host content root. Supply the bindings before startup. For a new workspace, the host activates version 1 automatically. Unchanged input preserves local edits. Changed input for an existing workspace stages a proposal for review. [Provisioning JSON and lifecycle](specs/workspaces.md#provision-and-stage)

For each named receiver, set `Destinations:{workspaceId}:{name}:Endpoint` on the host. Use an absolute HTTPS URL. Local development also accepts HTTP on loopback. The issue tracker uses `issue-review` and `issue-reporting`. Inventory uses `inventory-service`. For a service that fetches check inputs, set its `ReceiverSubject` and grant it the necessary workspace access. Keep any outbound `BearerToken` in server secret storage. A ready preview confirms that the bindings resolve locally. Test delivery separately. [Receiver configuration](specs/workflows.md#operate-named-destinations-and-failed-notifications)

Importing [Inventory](../examples/inventory.json) configures the approval notification. Supply your own receiver to reconcile stock outside the demo. Give it a separate API identity mapped to the `receiver` role through `inventory-services`. The portable `counter` and `receiver` roles can read Stocktake history. Neither has Stock history access. The counter can create and read Stock, while the receiver can read and edit it. The receiver lacks Product and Warehouse read access, so the API hides their references. [Portable permission test](../OpenKern.Tests/InventoryDocumentTests.cs)

In the demo, all four people can inspect both histories. The [demo service](../tools/BoardWalkthrough/InventoryReceiver.cs) uses client credentials, reads the exact approval and Stock revisions, and can look up Product and Warehouse. Only **On hand** is editable by the service. Decide which grants your receiver needs before using this pattern with a portable definition. [Demo reconciliation limits](browser-walkthrough.md#approve-a-stocktake)

If operators save connections in **Integrations**, persist and back up the ASP.NET Core Data Protection key ring separately from the receipt key. Replicas need the same keys and application discriminator to open saved connections. [Preserve saved connections](specs/run-headless.md#preserve-saved-connections)

## Connect the browser

Anyone can read the browser settings. In the release archive, configure `client/appsettings.json`. Keep passwords, tokens, private keys and client secrets off the site.

- Set `ApiBaseUrl` to `api/` when the browser and API share an origin. The client resolves relative paths against its base address. Use an HTTP(S) base URL without a query or fragment.
- Set both `Oidc:Authority` and `Oidc:ClientId` to enable sign-in. Use a public browser client. Set `Oidc:ApiScope` if the provider requires a scope to issue tokens for the host’s configured audience.
- Follow the [browser JSON and routing example](specs/run-headless.md#publish-the-browser-client) to register callback URLs and route API requests. Sign in as a mapped reader, open a workspace and reload its URL. A request to `/api/workspaces` without a token should return HTTP 401.
