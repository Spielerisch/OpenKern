# Frontend architecture

OpenKern.Client is a standalone .NET 10 Blazor WebAssembly application. The browser downloads static files and calls the headless host over HTTP. OpenKern.Shared is the common class library. The host and the browser each reference it directly. They can be built, published and deployed independently. [Backend architecture](architecture.md) · [Frontend scenarios](specs/frontend.md) · [Blazor hosting model](https://learn.microsoft.com/en-us/aspnet/core/blazor/hosting-models?view=aspnetcore-10.0)

```text
OpenKern.Client ──references──▶ OpenKern.Shared ◀──references── OpenKern
      │                                                          ▲
      └────────────────── authenticated REST ────────────────────┘
```

## Capability ownership

Use the host’s capability names on both sides. A feature gains a layer when it has work for that layer. The first client capability, QueriesAndExport/Views, implements the shared IWorkspaceDirectory contract over HTTP. The host implements the same operations over its permission-checked queries. Product screens can use that contract without constructing URLs or deserializing JSON in Razor.

| Location in OpenKern.Client | Owns |
| --- | --- |
| Program.cs and Configuration | Startup, BlazorBlueprint services, public OIDC settings, API base address and DI registrations. |
| Layout and Pages | Application shell, router, authentication callback and keyboard focus after navigation. |
| Components/&lt;group&gt;/&lt;capability&gt;/Pages and Components | Routable feature screens and their local controls. Pages coordinate loading and cancellation. Controls receive values and raise events. |
| Components/&lt;group&gt;/&lt;capability&gt;/Contracts and DataAccess | Keep browser-specific operations local. Implement shared API contracts in DataAccess. Pass cancellation tokens and preserve HTTP failure status for the screen. |
| Components/&lt;group&gt;/&lt;capability&gt;/Business | Introduce a scoped coordinator when a workflow needs state across components, such as a workspace proposal editor. Keep transient field input local to its form. |

A route identifies the workspace, view and open document. Include the actor, workspace, language and active definition version when caching versioned data. Reload authorized data when identity or workspace changes. A record’s transition capabilities can change after any write. The document screen refreshes committed values after a pending check finishes. [Discovery and board API](specs/queries.md#open-my-open-issues-from-sign-in)

The board and table link to the same issue dialog. Its reader in DocumentsAndRelationships/Documents loads the document and, while it is locked, its current attempt. The dialog uses the document’s readable field schema and allowed transitions. It shows proposed values from the current attempt in a separate panel. Dismissing it reloads the saved view and returns keyboard focus to the issue, or to the heading if the issue has left the view.

#The workspace setup page edits a portable definition and selects each editor by document type. Its authenticated HTTP client stages and inspects proposals, confirms state mappings, and applies a reviewed revision. A reviewer’s impact table starts from authorized diagnostics. Record numbers and titles come from separate permission-checked reads. The linked-record page follows the owning reference and reads the incoming list under the same caller.

The header’s **Language** control selects English, German or the browser default. Before Blazor starts, the client reads `openkern.language` from local storage. A saved `en` or `de` sets the application culture for interface resources and workspace label requests. With no valid override, the browser culture retains its regional tag, such as `de-CH`. Changing the preference reloads the current URL. The choice applies to all accounts on this site in the same browser profile.

Published workspace translations resolve per label in OpenKern.Shared. A German resource assembly supplies the client’s controls. The setup preview uses the same label resolver and condition evaluator as the host.

## Sign-in and session changes

The static entry document shows the OpenKern wordmark and download progress while WebAssembly starts, including on an issue link or a sign-in callback. Blazor then resolves the browser session and loads the requested screen. Server prerendering of a personalized board would require the rendering host to authenticate the initial HTML request and fetch the board under that identity. The standalone client keeps those reads in the browser. [Blazor loading progress](https://learn.microsoft.com/en-us/aspnet/core/blazor/fundamentals/startup?view=aspnetcore-10.0#blazor-webassembly-app-loading-progress) · [Blazor component prerendering](https://learn.microsoft.com/en-us/aspnet/core/blazor/components/prerender?view=aspnetcore-10.0)

The router requires a signed-in user for every feature page, including a direct link to an issue or attempt. The OIDC callback runs before this check. Signing in returns to the original URL. Changing account recreates the feature components so board rows, form inputs and pending receipts are loaded for the new user.

Every feature uses the scoped workspace HTTP client. It obtains a bearer token for the configured API. If it cannot obtain a token or the API responds with HTTP 401, the router closes the feature and offers sign-in again. The user can reopen the issue and review its current state before submitting a write. HTTP 403 leaves the session active and lets the feature explain the denied operation.

The transition form and HTTP client live under WorkflowAndDelivery/TransitionAttempts. The form submits the document revision and permitted field changes with a request ID. Retrying an unconfirmed submission reuses that ID and payload. For a checked transition, the receipt’s attempt ID travels in the issue URL so a reload can recover the result. The API checks access to that individual attempt before returning its outcome or a decline reason. [Close scenarios](specs/workflows.md#closing-an-issue)

## Shared code and authority

OpenKern.Shared contains wire requests and responses, portable definition types, and deterministic rules that accept supplied values. A single implementation handles required values, scalar and reference formats, date and quantity comparisons, saved condition matching, language tags, label fallback and references between definition entries. The API and draft editor can apply these rules to the same inputs. Validate raw JSON for portable text and keys before binding. Check named references on a structurally complete definition. Keep the original definition JSON for proposal edits so omitted properties, empty collections and portable IDs retain their meaning.

The host applies the published schema on import, reads live grants, verifies reference targets and uniqueness against PostgreSQL, projects visible fields, rechecks pending writes and commits revisions. The board consumes the server’s permitted inputs and actions. Role and rule previews use explicitly supplied sample records. Public configuration in the WASM bundle contains only browser connection settings. The OIDC client uses the authorization code flow with PKCE. API access tokens are scoped to the configured API address.

## Recurring UI components

Use BlazorBlueprint controls directly for ordinary inputs and layout. The following candidates earn a shared OpenKern component when multiple screens need the same domain behavior. Keep the first use with its owning feature. [BlazorBlueprint components](https://github.com/blazorblueprintui/ui) · [Interaction specification](specs/frontend.md)

The shared header’s **Theme** control switches light or dark mode for this browser. Installation theme managers also get **Manage OpenKern theme**. The editor previews semantic colors, font families and corner radius for both modes. Paste a tweakcn CSS export with `:root` and `.dark` blocks or a shadcn registry item with `cssVars`, then publish. OpenKern reads supported token values from the import. The published palette is stored in PostgreSQL. The public presentation asset at `/assets/openkern-theme.json` supplies the sign-in screen with the published tokens. Deployments proxying only `/api` should also forward this asset to the host. Publishing checks the installation claim and the revision the editor opened. [shadcn theme tokens](https://ui.shadcn.com/docs/theming) · [tweakcn](https://tweakcn.com/)

Workspace **Configuration → Appearance → Workspace theme** stores explicit overrides under `appearance.theme.light` and `appearance.theme.dark` in the portable definition. Saving stages the change for the ordinary workspace review and activation flow. Clear a value to inherit the installation setting again. Cards, sidebar accents, links and focus rings derive from semantic tokens where an explicit value is absent. Existing element colors and icons continue to identify individual records and workflow states.

| Candidate | First consumers | Behavior to share | Blueprint building blocks |
| --- | --- | --- | --- |
| Workspace navigation | Board, Stock, setup | Use permitted entries, preserve stable IDs and mark the current location. | Sidebar, Breadcrumb, Select |
| State and status badge | Cards, table rows, issue detail, migration preview | Resolve the label, color and icon together. Preserve text and accessible names. | Badge |
| Field value and field editor | Detail, Close dialog, rule examples | Render by field type, honor read-only and required inputs, handle hidden or deleted references. | Input, Checkbox, DatePicker, Select, form fields |
| Document reference | Issue card, Stock table, incoming list | Render an authorized target label and link from its ID. | Link, Badge |
| Transition dialog | Card move, issue detail | Choose an allowed action, gather inputs, keep proposed values separate while pending. | Dialog, Button, Alert |
| Condition editor | Library, field rules, permission grants | Bind field, operator and typed operand by ID. Preview against a supplied sample. | Select, Input, Checkbox |
| Review and change summary | Proposal review, translations, appearance | Compare current and draft values and show separate edit and publish rights. | Table, Dialog, Badge |
| Query result states | Board, table, workspace picker | Share loading, empty, forbidden and retry behavior while preserving accessible focus. | Skeleton, Empty, Alert, Button |

## Initial workspace proposals

The setup route checks workspace discovery for the installation creation right. Committed form changes live in tab session storage keyed by issuer and subject. Edits to an existing definition also use the workspace ID and active version, and corrections to a saved proposal include the proposal ID and revision. The editor checks current access before restoring a draft. The editor keeps the portable JSON intact, uses the shared reference validator and submits it through the scoped bearer client. The first successful stage opens a URL containing both returned IDs. Reopening that URL fetches the proposal under current permissions. Corrections use PUT on the same proposal and refresh its server preview.

## Run and publish

The shared Rider profile **OpenKern Board · Demo** starts an isolated PostgreSQL database and a loopback Keycloak realm. The WASM client obtains the public issuer and client settings from the walkthrough host and signs in using the authorization code flow with PKCE. The host forwards the browser’s bearer token. The API validates its signature, issuer and API audience, then maps the subject and groups to workspace roles. Seeding and the external services use separate service accounts. Sign in as `admin` and pick **Project management → Issue → My open issues** to see 337 assigned issues. Switch to **Open issues** to see all 1,005. Board and Table share the same query. Refreshing a saved URL restores the workspace, view, layout and result page. [Run the browser client](browser-walkthrough.md)

Run `dotnet run --project OpenKern.Client` and open `http://localhost:5192` for the standalone client. The default API base is `api/` relative to the application. For separate origins, set `ApiBaseUrl` to the API URL including its `/api/` path and allow the browser origin on the gateway.

From the repository root, publish the static files and check the dependency graph and the binaries under the deployment root. Deploy the verified `wwwroot` to a static web server with an index fallback for client routes.

```sh
dotnet publish OpenKern.Client -c Release -p:ContinuousIntegrationBuild=true -o OpenKern.Client/bin/browser
python3 scripts/verify-client-publish.py OpenKern.Client/bin/browser/wwwroot
```

The check requires OpenKern.Client and OpenKern.Shared as the only OpenKern code assemblies in the bundle and permits the client’s German text resources. It also checks for server packages and binaries such as EF Core, Npgsql and the bearer-token validator. OpenKern.Shared uses only the .NET base libraries. Machine check payloads, startup provisioning and administrative recovery contracts live with their host capabilities.

For sign-in, set `Oidc:Authority`, `Oidc:ClientId` and the installation’s `Oidc:ApiScope` in the published client settings. Register the client as a public SPA with `/authentication/login-callback` and `/authentication/logout-callback` under its deployed base URL. Serve via HTTPS and route `/api/` to the host before applying the SPA fallback. If the issuer or client ID is missing, the browser shows the sign-in configuration message and does not create workspace API clients.
