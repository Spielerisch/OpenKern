# Deploy OpenKern

Verify the archive from its directory with `shasum -a 256 -c openkern-<commit>.tar.gz.sha256`, substituting the commit ID. Extract the matching `.tar.gz` into an empty directory. Check `COMMIT` and `RELEASE-NOTES.md`. The API runs from `host/` and the optional browser site is in `client/`. For a standalone host publish, use the directory containing `OpenKern.dll`.

Install the ASP.NET Core 10.0.16 runtime or a newer 10.0 servicing patch. Verify both `Microsoft.NETCore.App` and `Microsoft.AspNetCore.App` with `dotnet --list-runtimes`. Supply PostgreSQL and an OIDC issuer. PostgreSQL 18.6 is used in the rehearsal.

Before upgrading, pause traffic and webhook delivery, stop the old host and take a database backup. Retain the old binaries, deployment settings, receipt key and Data Protection keys. Run the following steps from the host directory.

## Prepare the installation

Apply the bundled SQL to the target database using a PostgreSQL account that can manage the schema. Set
`OPENKERN_POSTGRES_URL` to a libpq connection URI for that database before running this command. The script can be
reapplied during an upgrade.

```sh
psql "$OPENKERN_POSTGRES_URL" -X -v ON_ERROR_STOP=1 -f migrations.sql
```

Supply these settings through environment variables or the host configuration.

| Setting                                                       | Value                                                                                                                                                                    |
|---------------------------------------------------------------|--------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `ConnectionStrings__OpenKern`                                 | Npgsql connection string for that same database, such as `Host=localhost;Database=openkern;Username=openkern;Password=…`.                                                |
| `Authentication__Authority` and `Authentication__Audience`    | The trusted HTTPS issuer URL and the audience of its API access tokens.                                                                                                  |
| `ThemeManagement__Claim` and `ThemeManagement__Value` | Map the installation theme manager to an identity-provider claim, for example `groups` and `theme-managers`. Only callers with this grant may publish at `PUT /api/installation/theme`. |
| `WorkspaceCreation__Claim` and `WorkspaceCreation__Value`     | The issuer’s claim and value that authorize workspace creation, for example `groups` and `workspace-creators`.                                                           |
| `DocumentWrites__ReceiptKey`                                  | A base64-encoded secret containing at least 32 random bytes. Generate once, store in the installation’s secret store, and use the same key across restarts and replicas. |
| `ConnectionManagement__Claim` and `ConnectionManagement__Value` | Optional installation claim for editing webhook URLs and tokens, for example `groups` and `integration-operators`. The operator also needs the workspace action `manageDestinations`. |
| `Administration__HumanClaim` and `Administration__HumanValue` | The trusted claim and value identifying human administrators for verified handovers.                                                                                     |

Run `dotnet OpenKern.dll` in the extracted directory. The matching definition schema is served at
`/schemas/workspace-definition.schema.json`.

Workflow delivery uses one PostgreSQL session per enabled worker to listen for committed queue changes. Workers also wake when a retry, lease or deadline comes due. A recovery scan runs at most 60 seconds after an idle queue check by default. Set `WorkflowDelivery__PollMilliseconds` to change this fallback interval.

### Preserve saved connections

The Integrations screen stores customized receiver settings in PostgreSQL using ASP.NET Core Data Protection. Keep the key ring on persistent storage shared by replicas of this installation. Use a stable content root across upgrades and replicas so that the application discriminator remains the same. For example, mount the release at `/app` in each container and persist the service account’s key directory separately. Check the actual key location and storage protection for the hosting environment. Restrict its access to the service identity and protect backups separately. [Key storage defaults](https://learn.microsoft.com/en-us/aspnet/core/security/data-protection/configuration/default-settings?view=aspnetcore-10.0) · [Application isolation](https://learn.microsoft.com/en-us/aspnet/core/security/data-protection/configuration/overview?view=aspnetcore-10.0)

Back up the entire ring, including older keys. After a restore, start with `WorkflowDelivery__Enabled=false`. Check a known customized connection in **Integrations** and confirm the expected destination and token indicator. Missing keys make those connections unavailable. Recover the keys or have the authorized operator replace the connection before resuming delivery. Keep `DocumentWrites__ReceiptKey` in the secret store as a separate secret.

### Publish the browser client

1. Serve only the contents of `client/` at the HTTPS origin root. Route `/api/`, `/schemas/` and `/assets/openkern-theme.json` to the host before routing browser links to `index.html`. Serve WebAssembly with `application/wasm`. Keep missing framework files as errors.
2. Register a public SPA using authorization code with PKCE. Register the origin’s `/authentication/login-callback` and `/authentication/logout-callback` URLs. Configure the API scope to issue the audience trusted by the host.
3. Override `client/appsettings.json` at deployment with the public settings below. Keep all secrets on the server. Replace the example issuer, client ID and scope with the installation values.

```json
{
  "ApiBaseUrl": "api/",
  "Oidc": {
    "Authority": "https://identity.example.org/realms/openkern",
    "ClientId": "openkern-browser",
    "ApiScope": "openkern-api"
  }
}
```

Sign in with a mapped reader, open an authorized workspace and reload its URL. Confirm a signed-out request to `/api/workspaces` receives HTTP 401. On upgrade, verify a known record, revision, request replay and receiver binding before opening traffic.

### Roll back an upgrade

Keep the failed database isolated. Restore the pre-upgrade backup to another empty database and deploy the prior host and browser with their original settings and keys. Verify the migration history, a known document, its audit revision and an idempotent retry. Reconcile later writes, revocations, erasures and downstream effects before restoring access or enabling callbacks.

### Optional translation service

Suggestions are off by default. The installation operator can enable one provider for workspace definition editors.
Supply the full translation endpoint and keep the API key in the installation’s secret store. These settings apply
across workspaces.

| Environment variable           | LibreTranslate                                                                                                    | DeepL                                                                                                      |
|--------------------------------|-------------------------------------------------------------------------------------------------------------------|------------------------------------------------------------------------------------------------------------|
| `TranslationService__Provider` | `LibreTranslate`                                                                                                  | `DeepL`                                                                                                    |
| `TranslationService__Endpoint` | A LibreTranslate-compatible `/translate` endpoint, such as `http://localhost:5000/translate` for a local instance | `https://api-free.deepl.com/v2/translate` for API Free or `https://api.deepl.com/v2/translate` for API Pro |
| `TranslationService__ApiKey`   | Set if the instance requires a key                                                                                | Required                                                                                                   |

Use HTTPS for a remote endpoint. Set the provider to `None` to turn off suggestions. Only an explicit suggestion request
contacts the provider. Board reads and manual publishing work independently. Supported target languages depend on the
selected
service. [LibreTranslate API](https://docs.libretranslate.com/api/operations/translate/) · [DeepL API](https://developers.deepl.com/api-reference/translate/request-translation)

## Activate the two examples

Set `OPENKERN_URL` to the host URL and `TOKEN` to an access token with the installation’s workspace creation claim.
Import the issue tracker, then repeat the command with `examples/inventory.json`. Save each returned workspace ID and
proposal ID.

```sh
curl --fail-with-body "$OPENKERN_URL/api/workspaces" \
  -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  --data-binary @examples/issue-tracker.json
```

1. GET `/api/workspaces/{workspaceId}/proposals/{proposalId}` using the same token. The preview lists any missing
   destinations.
2. Configure the HTTPS endpoint for each remote receiver (HTTP is accepted only on loopback) in the host settings under
   `Destinations:{workspaceId}:{name}:Endpoint`. The issue tracker uses `issue-review` and `issue-reporting`. Inventory
   uses `inventory-service`. For `issue-review`, also set `ReceiverSubject` under that destination to the checking
   service’s OIDC subject. Its token needs the `issue-services` group to read the proposal data. Make the settings
   available to the running host.
3. Review each preview again. When `ready` and `canApply` are true, POST `{}` as JSON to
   `/api/workspaces/{workspaceId}/proposals/{proposalId}/apply`. Send the reviewed `revision` in a quoted header
   such as `If-Match: "<revision>"`. If the server returns `412 proposal_changed`, reopen the preview and review
   the changes. Each successful response reports `activeVersion: 1`.
4. GET `/api/workspaces/{workspaceId}/definition` with a token mapped to `issue-admins` or `inventory-admins` in the
   respective workspace. The response contains the active definition and its version.
