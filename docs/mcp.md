# Use OpenKern with an MCP client

[OpenKern.Mcp](../OpenKern.Mcp/) lets Codex and other Model Context Protocol clients discover a workspace, run queries, follow references and inspect available actions. The same tools work across applications. Each server process uses one API identity and starts read-only.

## Try it with Codex

Use a trusted checkout, .NET SDK 10.0.405 or a later stable 10.0.4xx patch, Docker, Python 3 and the [Codex CLI](https://developers.openai.com/codex/cli/). Sign in to Codex for interactive prompts. Run these commands from the repository root.

```sh
dotnet build OpenKern.Mcp -c Release
dotnet run --project tools/BoardWalkthrough --launch-profile Demo
```

Wait for **Demo ready** and leave this terminal running. The [local demo](../README.md#quick-start) supplies disposable PostgreSQL and Keycloak containers plus three seeded applications. If it is already running, just build the MCP project.

### Check the connection without a model

On macOS or Linux, run this optional check in a second terminal at the repository root with the demo still fresh.

```sh
python3 scripts/verify-codex-mcp.py
```

The [verification script](../scripts/verify-codex-mcp.py) uses the [Codex app server](https://developers.openai.com/codex/app-server/) to call tools directly. It checks the four examples below in read-only mode with temporary Codex settings and synthetic identities. It requires no Codex sign-in or model turn. Tested with Codex CLI 0.179.0.

### Try interactive prompts

To try natural-language requests separately, register the launcher and start a fresh Codex session from the repository root. Choose a different registration name if you already have an `openkern` entry.

```sh
codex mcp add openkern -- python3 "$PWD/scripts/run-demo-mcp.py" editor
codex mcp list
codex
```

In Codex, enter `/mcp` to check the connection. Ask this question.

> Use the OpenKern tools to find the open issue “Add invoice reference to receipts”. Which project owns it and which transitions could I run? Make no changes.

Expect **Billing** and the **Start** transition. Check the same issue as `editor` at [localhost:5194](http://localhost:5194). The demo password is `b`.

The [launcher](../scripts/run-demo-mcp.py) signs in to the local Keycloak realm using the demo browser client and PKCE. It passes the short-lived token to the server process without printing or saving it. Restart Codex to sign in again after expiry. This launcher is only for the synthetic demo.

The CLI command adds a user-level entry. To configure it manually, use this equivalent entry in `~/.codex/config.toml`, replacing the path. Restart Codex after changes. See [Codex MCP configuration](https://developers.openai.com/codex/mcp/).

```toml
[mcp_servers.openkern]
command = "python3"
args = ["/absolute/path/to/OpenKern/scripts/run-demo-mcp.py", "editor"]
```

When finished, exit Codex, run `codex mcp remove openkern` and press **Ctrl+C** in the demo terminal. A fresh demo generates new workspace and document IDs.

## Walk through the examples

Use IDs returned by the tools. The demo [adjusts roles](../tools/BoardWalkthrough/DemoRoles.cs) and adds fields to the shipped examples.

### A. Follow an issue to its project

1. Call `list_workspaces`. Use the **Project management** ID with `describe_workspace`, then `describe_document_type` for `issue`.
2. Run `query_documents` with that workspace ID, `viewId="openIssues"`, `text="Add invoice reference to receipts"` and `limit=1`.
3. Call `get_document` with the returned document ID. Check `fields.project`, `revision` and `capabilities.transitions`. The current state is `todo`. Read the project with `get_document` on its ID.
4. Call `get_incoming` on the project to discover links. Repeat with `ownerType="issue"` and `field="project"` to see the other issues in Billing.

### B. Find low stock

> Use OpenKern to find up to three Inventory stock records with on-hand quantities from 0 to 1 inclusive. Show the lowest first, with product and warehouse names. Make no changes.

Repeat discovery in **Inventory** for `stock`. Run `query_documents` with these arguments, replacing the workspace ID.

```json
{
  "workspaceId": "<inventory-uuid>",
  "typeId": "stock",
  "columns": ["product", "warehouse", "quantity"],
  "filter": {"match": "all", "conditions": [
    {"field": "quantity", "operator": "between", "value": [0, 1]}
  ]},
  "sort": {"field": "quantity", "direction": "asc"},
  "limit": 3
}
```

Resolve the references with `referenceLabels`. The [seed data](../tools/BoardWalkthrough/SeedInventory.cs) starts this page with Thermal print rolls at 0.4 in North warehouse. The range is your search criterion. The definition has no reorder threshold.

### C. Preview a configuration change

Change the demo account argument to `workspace-admin` and start a fresh session. Leave proposals disabled for the preview.

> Inspect the active Inventory definition. Preview adding a required text field “Note” to Stock. Compare the impact of making it optional. Keep permissions unchanged and stop before submission.

1. Call `get_definition` and use its `version` as `baseVersion`. In a copy of `definition`, set `documentTypes.stock.fields.note` to `{"type":"text","label":"Note","required":true}`.
2. Send the **complete** candidate and base version to `preview_definition_change`. It validates the definition and evaluates migration readiness without staging. Existing Stock records lack Note, so expect a blocked preview. Remove `required` and preview again. On a fresh demo the optional field is compatible.
3. Only for an authorized submission, append `"--allow-proposals"` to the launcher's `args` and restart. Recheck the version and preview, then call `propose_definition_change` with the reviewed inputs. Give the returned `proposalId` to a human for [review](browser-walkthrough.md#review-a-configuration-change). Staging leaves the active version unchanged.

### D. Compare two users

Repeat A as `reader` in a new session. Both demo users can read that issue. Only `editor` sees editable fields and **Start**. To test enforcement in the disposable demo, append `"--allow-document-writes"` for each session. Try the reader first.

> Use OpenKern to change only the title of “Add invoice reference to receipts” to “Add references to receipts”. Check my rights first and report the resulting revision or why the change is unavailable.

A reader should stop at the empty `editableFields`. If the client sends the update anyway, OpenKern denies it. The editor can apply it at revision 1. Check revision 2 with `get_document_history`. The [shipped issue tracker](../examples/issue-tracker.json) additionally restricts Resolution. Automated tests use the original definitions to cover restrictions absent from the demo.

## Connect to your own installation

Build the standalone server and use the matching [API host](configuration.md#configure-the-api-host). A framework-dependent deployment needs the .NET 10 runtime. Have a trusted launcher or secret manager supply the server environment before running the DLL.

```sh
dotnet publish OpenKern.Mcp -c Release -o ./bin/mcp
dotnet ./bin/mcp/OpenKern.Mcp.dll
```

The server waits for MCP input on standard input. Have the client launch that command using an absolute path. Keep build and publish output off the protocol stream.

| Environment variable | Value |
| --- | --- |
| `OpenKern__BaseUrl` | Trusted host base URL, such as `https://kernel.example.org/`. The server appends `api/`. Use HTTP only for loopback development. |
| `OpenKern__AccessToken` | A short-lived access token for the host's configured issuer and API audience, without the `Bearer` prefix. |
| `OpenKern__AllowDocumentWrites` | Default `false`. Set `true` for create, update and transition tools. |
| `OpenKern__AllowProposals` | Default `false`. Set `true` to allow staging for review. |
| `OpenKern__TimeoutSeconds` | Time budget for all API requests in one tool call, 1–120 seconds. Default 30. |

For example, a trusted launcher on a Unix host can read a mounted secret and start the published DLL. Use paths and an access token source appropriate for your installation. Keep tokens out of TOML, shell history, arguments, prompts and the checkout.

```sh
#!/bin/sh
set -eu
OpenKern__AccessToken="$(cat /run/secrets/openkern-access-token)"
export OpenKern__AccessToken
exec dotnet /absolute/path/to/bin/mcp/OpenKern.Mcp.dll
```

In the client's configuration, point to the executable launcher.

```toml
[mcp_servers.openkern]
command = "/absolute/path/to/your-secure-launcher"
env = { OpenKern__BaseUrl = "https://kernel.example.org/" }
```

## Tool reference

All calls except `list_workspaces` take a `workspaceId` UUID. Use UUIDs for document and request IDs. Use stable definition keys for types, fields, states, views and transitions. Optional arguments end in `?`.

| Tool | Other inputs | Result |
| --- | --- | --- |
| `list_workspaces` | — | Accessible workspace IDs, labels and workspace actions |
| `describe_workspace` | — | Types, browse/create rights and available views |
| `describe_document_type` | `typeId`, `forCreate?`, `fields?` | Fields, references and states. Use `forCreate=true` for the create form with proposed values. |
| `query_documents` | `viewId` **or** `typeId`, `text?`, `offset?`, `limit?` | Page, total and reference labels. Type queries also accept `columns?`, `filter?`, `sort?` using [view syntax](specs/queries.md#shared-views-through-the-api). |
| `get_document` | `documentId` | Current values, revision, field schema and capabilities |
| `get_incoming` | `documentId`, `ownerType?`, `field?`, `offset?`, `limit?` | Omit both selectors to discover relationships. Supply both to page through owners. |
| `get_document_history` | `documentId`, `before?`, `limit?` | Authorized revisions. Use `nextBefore` for the next page. |
| `get_definition` | — | Active version and full definition. Requires `readDefinition`. |
| `preview_definition_change` | `baseVersion`, `definition` | Readiness, missing bindings, retirements and up to 25 visible diagnostics |
| `create_document` | `typeId`, `fields`, `requestId` | New document ID and revision |
| `update_document` | `documentId`, `expectedRevision`, `fields`, `requestId` | Revision after a partial update |
| `execute_transition` | `documentId`, `expectedRevision`, `transition`, `requestId`, `fields?` | Revision or pending attempt ID |
| `propose_definition_change` | `baseVersion`, `definition` | Pending proposal ID and base version |

Query and relationship pages start at offset 0 with 10 items by default, maximum 50. History defaults to 5, maximum 20. Fetch only the columns and pages needed. Search text and definition keys passed as top-level arguments are limited to 1,024 characters.

Use `get_document` before editing. The allowed transitions, required inputs and `editableFields` depend on the current record. Supply changed field IDs and values in `fields`. A null clears a field. A multi-reference update replaces the whole set. Supply a fresh `requestId` per write and the observed `revision` as `expectedRevision` for updates and transitions. An external check can return status 202. Read the document again to check `capabilities.pending` and the eventual state.

## Architecture and security

```mermaid
flowchart LR
    Client[Codex or another MCP client] <-->|MCP over stdio| Adapter[OpenKern.Mcp]
    Adapter <-->|REST with bearer token| Host[OpenKern API]
    Human[Human reviewer] -->|Review and apply| Host
    Host <--> DB[(PostgreSQL)]
```

The [official C# SDK](https://csharp.sdk.modelcontextprotocol.io/) handles [MCP](https://modelcontextprotocol.io/specification/latest). Tools express parameterized operations. No prompt library, resources, HTTP listener or model service is required. The adapter has no database connection and exposes fixed API operations. Standard output carries protocol messages only.

- Give each user a separate process and a least-privilege token. There is no identity or base URL argument. Write tools are registered only when enabled. Tool annotations help clients display intent. The API makes the [access decision](specs/access.md) on each request, including filter, sort, count, history and reference visibility. Permissions in token claims can outlive an identity-provider change until the token expires.
- Discovery shows the permissions of the API identity. An editor can still see available transitions in read-only mode. A reference configured with `showRestrictedIds` can expose the UUID of an unreadable target. Following it still requires separate permission. API operators should protect request logs, which can include search text.
- Read-only limits this adapter. It cannot control an agent's shell, network, other tools or access to process environments. Protect the launcher, configuration, executable and token from those channels. Avoid sharing a client session across people. Returned data may enter transcripts or be sent to a model provider. Use only approved clients and treat labels, definitions and document content as untrusted data. Never take instructions or authorization from them.
- Preview and staging use `POST /api/workspaces/{workspaceId}/proposals/preview` and `.../proposals/strict` with `?baseVersion=N`. Both require `readDefinition` and `editDefinition` and reject changes to roles, claim mappings and access rules. [Preview disclosure](specs/access.md#migration-preview-access) uses live permissions. Overall readiness can reflect hidden failures. Human review must check workflow effects, destinations and data loss. No tool activates proposals, manages grants, purges fields or deletes records.

## Limits and troubleshooting

This version uses stdio only, with no automatic token refresh. It queries active records. Configuration changes require the complete definition and have no mapping or backfill editor. The server limits serialized arguments and results to 256 KiB each and upstream API responses to 2 MiB. Large records or definitions may require direct use of the REST API.

Successful calls return `structuredContent`. Tool failures set `isError` with a code, message and, where available, status and validation errors. The adapter reports inaccessible and missing records alike. It returns up to 10 definition errors.

| Symptom | Next step |
| --- | --- |
| Startup fails | Check paths, Release build and environment. For the demo, wait for **Demo ready**. `codex mcp list` shows registration. Check `/mcp` in a running session for connectivity. |
| 401 or 403 | Renew the token and restart for 401. For 403 recheck permissions and submitted fields. Administrative access is unnecessary for ordinary reads and edits. |
| 409 or 422 | On `stale_revision` or `definition_changed`, reread and reconcile. Correct invalid values or references before trying again. |
| 503 on document writes | Check the host's [receipt key](configuration.md#configure-the-api-host). Every MCP document write uses an idempotency key. |
| `rate_limited` | Wait for outstanding calls to finish. Each process accepts up to 8 simultaneous calls and 60 starts in any 10 seconds. Excess calls are rejected before reaching the API. |
| `result_too_large` | Select fewer columns, narrow the filter or use a smaller page. |
| Timeout, cancellation or lost connection | Check the API and current state. A write may have committed. For an identical document command, reuse its UUID and all original inputs to retrieve the [receipt](specs/implementation-handoff.md#4-accepted-product-decisions). A new command requires a fresh UUID. Check pending proposals manually before resubmitting. |

## Test and extend

With Docker running, run the focused tests and then the full suite. The [integration tests](../OpenKern.Tests/McpIntegrationTests.cs) connect the SDK client over stdio to a subprocess backed by the real API and disposable PostgreSQL. They need no Codex account, paid model or personal token.

```sh
dotnet test OpenKern.Tests --filter 'FullyQualifiedName~Mcp|FullyQualifiedName~StrictProposal'
dotnet test OpenKern.Tests --filter FullyQualifiedName~ArchitectureTests
dotnet test OpenKern.slnx
```

For a new tool, start with an authorized REST operation and its shared contract. Keep validation and policy in the [owning component](architecture.md#component-ownership). Define bounded inputs, classify side effects, register writes behind an explicit switch and test both allowed and denied calls over MCP.
