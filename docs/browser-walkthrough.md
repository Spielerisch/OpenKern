# Browser walkthrough

Run the [local demo](../README.md#quick-start) from the repository root with .NET 10.0.405 or a later 10.0.4xx patch and Docker. These exercises use disposable data. Restart the walkthrough for fresh records between exercises.

```sh
dotnet run --project tools/BoardWalkthrough --launch-profile Demo
```

Wait for **Demo ready** after the 1,000 rollout issues are seeded. If port 5194 is busy, set `OPENKERN_WALKTHROUGH_PORT` to an available port in both the launch and verification shells and use that port in the browser.

In Rider, choose **OpenKern Board · Demo** and press Run.

## Demo accounts

Open [localhost:5194](http://localhost:5194), choose **Sign in** and enter a username from the table with password `b`. Each local Keycloak user keeps their role across all three demo workspaces.

| Username | What you can do |
| --- | --- |
| `admin` | Manage all records and workflows, configure workspaces, review and activate proposals, assign roles and manage integrations. You can also create workspaces and manage the installation theme and service connections. |
| `workspace-admin` | Administer records and roles, inspect and activate configuration, and manage delivery retries in all three workspaces. Workspace creation, installation theme changes and service connections require `admin`. |
| `editor` | Create and edit records, run workflows, cancel pending requests, export CSV, archive and restore records. Configuration and proposals are unavailable. |
| `reader` | Browse, search and read records and revision history. You cannot change records, run workflows, export CSV or access configuration. |

Everyone can read all 1,005 issues, 54 Stock records and three reservations, including their revision history. **My open issues** filters by assignee and shows 337 issues for `admin`, 334 each for `editor` and `reader`, and none for `workspace-admin`. **My reservations** filters by requester.

Use the workspace selector in the sidebar to switch applications and **Sign out** to switch accounts. Stopping the walkthrough disposes of Keycloak and PostgreSQL. Restarting it restores the three sample workspaces and clears the local services’ data.

Choose **Language** beside **Theme** to switch between **English** and **Deutsch**. The current page reloads, and this browser remembers the choice across workspaces and sign-ins. Select **Browser default** (**Browsersprache**) to follow your browser again. Workspace labels use published translations where available. Record titles and other entered values stay as written.

## Approve a stocktake

Sign in as `editor`. In the terminal where you started the walkthrough, open the private **Inspect stock** URL printed by `[Inventory service]`. This local service starts with an empty list of reconciled balances.

1. In **Inventory → Stock → Stock on hand**, find **Shipping labels** in **North warehouse**. Stock record **STK-2** has 180 on hand.
2. Open **Stocktake** and select the draft **ST-1**. It references **STK-2** and has a **Counted quantity** of 175. Choose **Submit** and confirm the transition. The stocktake moves to **In Review**. The stock record still shows 180 and the inspector stays empty.
3. Choose **Approve** on the stocktake and confirm the count of 175. Refresh the inspector after delivery. It shows 175 for Shipping labels in North warehouse, with `approvedRevision` 3 and `stockRevision` 2.
4. Open **Stock → Stock on hand**. If the table was open during delivery, reload it. The North warehouse row now shows 175. Select **STK-2 → Revision history** to see the edit by `inventory-service`. The same product’s quantities in West and East are unchanged.

The [inventory service](../tools/BoardWalkthrough/InventoryReceiver.cs) signs in with its own Keycloak account and reads the exact approved Stocktake revision. It updates only the linked Stock quantity in a separate commit. The count can appear shortly after approval. If the reply is lost, the service retries the same expected revision, quantity and idempotency key. It ignores duplicates and older approvals for that Stock record. [Receiver tests](../OpenKern.Tests/InventoryReceiverTests.cs)

The demo orders revisions by timestamps from a single host. It rejects ambiguous ties between different approvals. A manual quantity edit, warehouse move or product change after approval causes a conflict, including when a write races delivery. The service can supersede its own previous reconciliation. Check the current location and quantity before approving a fresh count. Failed notifications retry automatically until acknowledged or [skipped by an authorized operator](specs/workflows.md#operate-named-destinations-and-failed-notifications).

The inspector shows the last reconciled balance for each warehouse and product. Ordinary edits and moves do not sync. Use **Stock on hand** for current data. The inspector, ordering state and in-flight request keys live only in this process. A durable integration needs persistent delivery and write records plus a reliable ordering rule. Revision timestamps alone cannot establish commit order across concurrent transactions or hosts.

To run the same approval through the API, use `python3 scripts/verify-local-sign-in.py --approve-stocktake` on a fresh walkthrough. Set `OPENKERN_INVENTORY_INSPECTOR` to the current private inspector URL to check the external balance as well. Keep this URL local.

## Book equipment

Open **Workshop reservations → My reservations**. The demo starts with one draft for `admin` and two for `editor`. Open **Reservation** to see all three. The external booking desk checks availability across all requesters, and the calendar receives each confirmed booking. [Watch the workshop integrations](#watch-the-workshop-integrations)

1. As `admin`, open **Install bench vise** and choose **Confirm booking**. It reserves Drill A from June 10 until its return on June 12, 2027.
2. Sign in as `editor` and try to confirm **Fit cabinet hinges** for June 11. The check declines the overlap and the reservation stays in Draft. Edit its equipment to **Drill B** and confirm again.
3. Still as `editor`, confirm **Mount shelf brackets** on Drill A. Its June 12 start is the first booking’s return date, so both reservations fit.

To set up another draft, sign in as `admin` or `editor` and open **Workshop reservations → Reservation → New Reservation**. For **Requester**, choose **Demo Admin**, **Demo Workspace Admin**, **Demo Editor** or **Demo Reader**. Enter a purpose, select equipment, enter the dates and save. Editors and both administrators can confirm a draft for any requester. After confirmation, only the administrators can correct the booking fields. [Workshop definition](../tools/BoardWalkthrough/Workshop/reservations.json) · [Data administration](specs/access.md#assign-a-data-administrator)

As `admin`, open **Workshop reservations → Integrations** to edit the `booking` check or `calendar` notification. Choose a destination, edit its service URL or webhook token, and select **Save connection**. A new URL requires a fresh token or **Send without a token**. The receiving service must accept the token you choose. **Restore installation settings** reconnects the original walkthrough service and its token.

To change when a service runs, open **Configuration → Workflow**, select **Reservation → Confirm booking**, and edit the check or notification destination names. Choose **Review changes → Save proposal for review**, then activate the ready version. Service connection changes take effect on save. [Destination permissions and storage](specs/workflows.md#operate-named-destinations-and-failed-notifications)

To implement a receiver, open [External delivery in Swagger UI](http://localhost:5194/swagger/). It shows the webhook payloads, expected replies, retry behavior, and the endpoints for reading a pending check or a committed revision. The walkthrough also serves the [generated OpenAPI document](http://localhost:5194/openapi/external.json).

## Create a project and an issue

**Project management** (**Projektverwaltung** in German) contains five sample issues and 1,000 more across 20 rollout projects. In **Open issues**, search for `QA-1000` to find the last rollout issue, or search for `Fix invoice rounding` to inspect the pending check.

As `editor`, open **Project management → Project → New Project**, name it, and save. Under **My open issues → New Issue**, enter a title. Open **Project** and type part of the project name or number. Choose a match with the mouse or use the arrow keys and Enter. In **Related projects**, repeat the search to add more projects. Select the × beside a project to remove it. Assignee defaults to `editor`. Save, follow the Project link, or choose **Edit Issue** beside the title to change the issue. The record URL can be reopened after reload. [Document workspace requirements](specs/document-workspace.md)

Projects start **Open**. On the project you just created, choose **Close** under **Workflow** and confirm with **Close**. Press Escape to return to the project. Its linked issue stays visible, but **New Issue** disappears from the related lists. The **Project** and **Related projects** pickers offer only open projects for new links. Choose **Reopen** and confirm to accept new issues again.

## Search a collection, export it and change a link

On a fresh walkthrough, sign in as `editor` and open **Issue → Open issues**. Go to page two, enter `QA-01` in **Search this collection** and press Enter. The selection returns to page one with 100 matches. Switch to **Table**, go to the second page and reload. **Export CSV** downloads all 100 matching rows. To compare permissions, sign in as `reader` and repeat the search. You see the same 100 matches without an export button. Switch back to `editor` to continue.

Open **Project → Billing → Issue · Related projects**. Choose **Link existing…**, search for `QA-1000`, choose **Link…** and confirm with **Link record**. Reload Billing and choose **Remove link… → Remove link**. The issue keeps its original Project and any other related projects. This extra field is part of the walkthrough fixture.

In **Open issues**, search for **Fix invoice rounding** and open the pending request. **Keep waiting** leaves the request pending. **Cancel request → Confirm cancellation** discards the proposed resolution and unlocks the issue in its original state. To inspect the request as `reader`, do so before cancelling it.

To repeat these checks with Chromium, set `PLAYWRIGHT_MODULE` using the [local setup instructions](specs/staging-release.md) and run `node scripts/verify-workspace-ui.cjs` against a freshly started walkthrough. It also creates, moves, archives and restores a test issue. Restart the walkthrough before repeating the script.

## Move a record and inspect its history

To move an existing issue, open **Project management → Project → Billing** as `editor`. In the related **Issue** table, choose **Move…** next to **Add invoice reference to receipts**, select **Customer portal**, and choose **Move**. The issue leaves Billing. **Open destination** shows it in Customer portal at its new revision.

In **Inventory → Warehouse → North warehouse**, use the same controls to move **Packing sleeves** to **Overflow warehouse**. The stock record keeps its product and quantity. Choosing East warehouse first demonstrates the duplicate warehouse/product rule. The terminal can log a PostgreSQL duplicate-key error for the rejected move. Editors and both administrators can move Stock. The `reader` account can inspect the stock and its history.

After either move, open the Issue or Stock row at its destination and choose **Revision history**. The newest entry shows the actor, the UTC time, and the Project or Warehouse before and after the move. Choose **View snapshot** to reopen the fields at that revision, even after later edits. Readable parent names reflect their current labels.

To archive the moved record, open the **Record actions** menu beside its title and choose **Archive document → Confirm archive**. Open **Archive** from the workspace sidebar, filter by **Issue** or **Stock**, and open the record. Choose **Restore document → Confirm restore**. The record returns to its active collection with the same ID and issued number. **Revision history** shows the archive and restore above the earlier move. The `editor` account can archive and restore both Issue and Stock.

With the freshly seeded walkthrough running, `python3 scripts/verify-local-sign-in.py` checks all four logins, their visible workspaces and issues, Inventory access and stock ordering across both pages, access to definitions and revision history, and the identity on a seeded revision. [Development realm](../tools/BoardWalkthrough/Keycloak/openkern-realm.json)

## Follow a pending check

Open **Fix invoice rounding** from its board card or table row. Its current state is **In Progress**. The **Check pending** panel shows that **Close** requested a move to **Done** and explains when the issue unlocks. As `reader`, you can inspect the request and its proposed Resolution. Editors and both administrators can cancel it. The detail refreshes while the check is pending. Press Escape to return to the issue in the same layout.

As `editor`, open **Project management → Issue → Open issues**. Search for either title below. Both issues start **In Progress**. Choose **Close**, enter Resolution, and select **Request Close**. The local review service takes about seven seconds to reply, so you can reload the detail while the request is pending.

| Issue | What `editor` sees |
| --- | --- |
| Align warehouse labels | **Check approved**. The issue moves to Done with the entered Resolution and leaves Open issues. |
| Review supplier terms | **Check declined**. The reviewer explains that finance approval is missing. The issue stays In Progress with its previous Resolution and Close is available again. |

As `editor` on the **Open issues** board, you can drag a card to a lane or tab to **Move…** and choose a destination. **In Review → Request review** moves the card immediately. **In Progress → Resume** brings it back. Dropping an In Progress card on **Done** offers **Close** and **Close as duplicate**. Both require Resolution and wait for review. The board keeps a pending card in its current lane and refreshes the counts when the check finishes.

## Customize a view

As `admin`, open **Inventory → Stock → Stock on hand**. The first page shows 50 of 54 stock records, sorted by **On hand** from highest to lowest. Choose **View options → Save private view**, name it **Low stock first**, set **Sort by On hand** to **Ascending**, and save. Reopen it from the view tabs or **More views** under **Documents → Stock**. Sign out and sign in as `editor` in the same browser. The shared table is still available and the other account’s private view is hidden.

To build a query from scratch, open a type under **Documents** and choose **View options → Customize view**. Select columns, add conditions, and choose a sort field. **Apply** runs the query and **Save private view** keeps it for your account in this browser. As `workspace-admin`, use **Share with team** to open a proposal. Use the tabs to switch views. On phones, use the **View** picker. [Query walkthrough](specs/queries.md#browse-documents-and-save-a-query)

Use the paintbrush in the top bar to open the BlazorBlueprint theme picker. It remembers your appearance settings in this browser. Issue and workflow indicators use the workspace’s configured colors and icons.

## Review a configuration change

A ready proposal limited to shared views can be published from **Team views**. For a mixed change, mapping, backfill or uncertain comparison, follow **Review proposal** into Configuration. Inspect retiring fields, retained history, any direct role assignments you can see and the migration impact. A missing list gives no assurance that nobody is affected. After a conflict, reload and review the current revision before activating.

For automated checks, set `PLAYWRIGHT_MODULE` using the [Playwright setup](specs/staging-release.md). Run each command against its own fresh demo. The first changes a view proposal after review, checks the stale write, reopens the mixed proposal by URL and activates it from Configuration. The second approves the seeded count and checks the service edit in Stock history.

```sh
node scripts/verify-workspace-ui.cjs --review-proposal
# Stop and restart the demo before the next check.
node scripts/verify-workspace-ui.cjs --approve-stocktake
```

## Create and configure a workspace

### Change the Project management workflow

On a fresh walkthrough, sign in as `admin` and choose **Project management → Configuration → Workflow**. Select the Issue type. Select **Add state**, enter **Blocked**, and open its badge to choose **Flag** and **Terracotta**. Select **Add state to draft → Connect a transition**, name the transition **Block**, and choose **In Progress** as its source. Select **Add transition to draft → Review changes** to see the new state, its appearance, and the transition. [Studio specification and mockup](specs/configuration-studio.md)

To let both administrators and editors use **Block**, open that transition, expand **Role access**, and choose **Always** for `admin` and `editor`. Save the change to the draft. A conditional grant can limit the move to matching issues.

**Save proposal for review** creates a review link. Stay signed in as `admin` to inspect the proposal and activate the reviewed revision when it is ready. After activation, sign in as `editor`, open **Align warehouse labels** in **Open issues** and choose **Block** to move it from **In Progress** to **Blocked**.

For a translation-only change, sign in as `admin`, open **Workflow → Close → Translate action**, change the German label from **Schließen** to **Abschließen**, then choose **Review translation → Save changes**. Stage and activate the proposal. Sign in as `editor` and choose **Language → Deutsch**. The board shows **Abschließen** and falls back to **In Review** for the missing state translation. **Appearance** uses the same proposal flow. An installation can enable translation suggestions for saved proposals. [Configure a translation provider](specs/run-headless.md#optional-translation-service)

### Optional exercise with a blank workspace

Sign in as `admin` to create a workspace alongside the three seeded applications. In **Workspaces → New workspace**, enter **Support desk** and choose **Create draft**. Add **Issue** (`issue`, `ISS-`) and **Project** (`project`, `PRJ-`). To build a board, select **Start a board with a To do lane** on Issue and add a text field for its title. Choose **Set up administrator access**, add an administrator role and select the document types it can read. After activation, **Team views** lets you choose the type, columns, sort, filter and card fields.

To try the correction flow, leave the claim mapping empty and select **Review and activate → Save proposal for review**. From **Proposal is blocked**, choose **Fix administrator mapping**, map `sub` with value `admin` to the administrator role, then select **Review and activate → Update saved proposal**. The same proposal now shows **Ready for activation**. Draft edits survive a reload in the same tab. Once the proposal is saved on the server, its review URL can be reopened by its authorized creator. Choose **Activate version 1** to publish the workspace and open its shared views.

For an offline walkthrough, open the document mockup in a browser. Create an issue from **Open issues**, follow its project, and try a workflow action. The workspace selector also opens Inventory, and **Configuration Studio** opens the definition editor. [Interactive document workspace](design/configuration-studio.html) · [Document workspace requirements and acceptance cases](specs/document-workspace.md)

For an existing installation, run `OpenKern.Client` with its public API and OIDC settings. [Frontend architecture and deployment](frontend-architecture.md)

## Watch the workshop integrations

The booking desk and calendar run as separate local processes. Each signs in to Keycloak with its own service account and calls OpenKern over HTTP. Open the **Inspect appointments** URL printed by `[Workshop calendar]` in the Run console. The calendar starts with an empty JSON list. The URL and both systems’ data last for one walkthrough run.

To build a similar integration, name a notification on the transition in the [definition](../tools/BoardWalkthrough/Workshop/reservations.json) and [bind its endpoint](configuration.md#load-an-application) for that workspace. Authenticate the incoming POST and scope it to the workspace from the trusted binding. Use the supplied `documentId` and `revision` to fetch `GET /api/workspaces/{workspaceId}/documents/{documentId}/revisions/{revision}` with the service’s own token. Grant it `read` and `readHistory` for the relevant type. Record the change and its delivery identity together before acknowledging with a 2xx response. For a decision that must happen before commit, use a [workflow check](../tools/BoardWalkthrough/Workshop/BookingReceiver.cs) instead.

1. As `admin`, confirm **Install bench vise**. The console shows the booking desk’s decision. After OpenKern commits, the calendar fetches the exact revision in the notification. Refresh the inspector to see the purpose, drill, dates, revision, and delivery count.
2. As `editor`, confirm **Fit cabinet hinges** on the same drill. The booking desk logs the decline. The calendar still has one appointment.
3. To exercise a lost acknowledgment, set `OPENKERN_CALENDAR_RETRY_ONCE=1` in the Rider run configuration and restart, or run the command below. Confirm the first booking. The calendar saves it and returns HTTP 503. After about 30 seconds, refresh the inspector. The same appointment now shows `deliveries: 2`.

```sh
OPENKERN_CALENDAR_RETRY_ONCE=1 dotnet run --project tools/BoardWalkthrough --launch-profile Demo
```

The [calendar receiver](../tools/BoardWalkthrough/Workshop/CalendarReceiver.cs) identifies an appointment by workspace, document and revision. A retry increments the delivery count on the existing appointment. The demo keeps this dictionary in memory. A receiver that must recognize retries across restarts needs to persist that identity along with the business change.
