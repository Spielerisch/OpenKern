# Views, search, and CSV export

**Owners.** Views executes the shared view stored in Configuration. Search owns document-number lookups and configured text search. Exports consumes the authorized view results and streams CSV. Each uses Authorization’s current document and field decisions, including when reading another component’s data through a projection. [Architecture](../architecture.md#queries-and-export)

## Open My open issues from sign in

Lukas signs in with the Issue tracker’s Assignee role. Starting without a workspace ID, he can open his board in three requests. Each accepts an optional `language`, such as `de-AT`, and resolves labels from the published definition.

| Request | What to use |
| --- | --- |
| `GET /api/workspaces` | Read `canCreateWorkspace` and the `workspaces` array. Use each entry’s `workspaceId`, localized label, appearance and effective `workspaceActions` for the switcher. The list includes active workspaces reached by claim mapping, direct role assignment, or a currently readable direct document grant. |
| `GET /api/workspaces/{workspaceId}/views` | Each runnable view supplies its `viewId`, label, `typeId` and optional appearance. Pick **My open issues**. A conditional assignee grant can open an empty board before anyone assigns Lukas work. |
| `GET /api/workspaces/{workspaceId}/views/run?viewId=myOpenIssues` | Use `items`, `total` and `presentation`. The caller’s subject supplies the **me** filter. An assignee needs no definition or history permission for these three requests. |

Use the returned IDs for subsequent requests, including when a label changes language. Re-read discovery after an authorization or definition change. The server rechecks permissions on every view execution. [Discovery and board tests](../../OpenKern.Tests/FrontendBoardTests.cs)

## Browse documents and save a query

Open a type under **Documents**. The **View** selector switches between **All documents**, team views, and private views for that type. All documents starts as a table with all currently readable columns and stable document ID ordering. **Customize view** lets the reader select columns, sort by a scalar field, and build nested AND/OR groups with Blazor Blueprint’s filter builder. The available operators follow the field type. For example, text supports **Contains**, quantities support **Between**, and workflow states support **In**. **Apply** runs the query for the current session. **Save private view** stores the query in this browser under the workspace and the signed-in issuer and subject.

Choose **Board** or **Table** to remember that layout across **All documents** and team views for the same document type. This browser keeps the choice separately for each account and workspace. Private views open in their saved layout. A link that specifies a layout opens in that layout without changing your preference.

The client posts the type, columns, sort and filter to `POST /api/workspaces/{workspaceId}/views/query?offset=0&limit=50`. Only the type ID is required. Omit columns to request all available columns or send an empty array for record identity only. Filtering, sorting, totals and paging run on the server with the same document, field, state and reference checks as published views. A private query can run in a workspace with no published views. Browser storage contains the query settings. Opening it requests fresh rows.

A private preset saved from a published view can also follow that view’s current filters and columns, with its own layout and sort direction. Existing private links use the same account and workspace scope.

**Share with team** stages a named team view from the query. **Team views** lets definition editors add, edit and remove team views. With activation permission, use **Publish changes** only for a ready proposal whose entire change is limited to team views. Other proposals, including changes with mappings or backfills, go through [full configuration review](../browser-walkthrough.md#review-a-configuration-change). Until activation, teammates continue to see the currently published version. Each teammate’s own read grants determine whether they can run it and what appears in its results.

## Rendering the board and Close dialog

The `presentation` object gives the view and type labels, ordered visible columns, card field bindings, sort and filter descriptions, and workflow lanes. Each lane includes its state ID, localized label, count and optional appearance. Counts cover the full authorized, filtered result on every page. An empty lane carries a zero. A type without a workflow has an empty lane list. A filter carries `actor: "subject"` for **me**. A protected reference operand is withheld from its description.

A definition can set `workflow.stateOrder` to an ordered array of state IDs. Any remaining states follow in deterministic order, with the initial state first among them and terminal states last. Each view can map its `card` slots to fields on its type. Title and assignee use text fields, group uses a single reference, and flagged uses a Boolean. The issue tracker groups cards by Project and Inventory groups stock by Warehouse. Each row’s `cardFields` carries the visible values keyed by field ID. `groupCount` counts distinct readable group records across the result. `referenceLabels` resolves the page’s readable targets using the target type’s optional text `displayField`, with its document number as a fallback. An archived target uses its number. Without a readable label or number, the frontend can show the authorized ID. CSV retains its configured columns.

Open `GET /api/workspaces/{workspaceId}/documents/{id}?language=de` for the issue dialog. Active documents include `fieldSchema` for readable fields, including blank read-only values. Each permitted transition under `capabilities.transitions` gives its label, target state and label, `requiresCheck`, visible `inputFields`, and currently visible `requiredFields`. When Flagged is off, Resolution may still appear in the inputs. Intersect the input list with `editableFields` to decide which values the user may change. The server validates the submitted values again.

When `capabilities.pending` is true, read `GET /api/workspaces/{workspaceId}/documents/{id}/attempts/current?language=de`. Document read permission gives access to the pending move’s ID, labels, source, destination and `proposedChanges`. Only submitted edits visible under current field and target permissions are projected. Poll the document or this endpoint. A readable document with no pending move returns `204` from the endpoint. After it finishes, refresh the document for its committed state. [Pending Close and permissions](../../OpenKern.Tests/FrontendBoardTests.cs)

## Shared views through the API

Each key in the optional top-level `views` object identifies a saved view. Supply its `label`, document `typeId`, and one `sort` with a field ID and direction (`asc` or `desc`). Optional `columns` select the business fields to return. With no columns, each row contains document metadata and an empty `fields` object. Optional `filter` combines its `conditions` and optional child `groups` with `match: "all"` or `"any"`. Each group uses the same structure. Use an empty conditions array for a group containing only child groups. All filter fields, including those in nested groups, must be readable before evaluating a row. Definitions already in use can acquire views through the normal proposal and activation flow. [Schema](../../OpenKern/wwwroot/schemas/workspace-definition.schema.json) · [Issue tracker example](../../examples/issue-tracker.json)

| Condition | Meaning |
| --- | --- |
| `{"system":"state","operator":"notEquals","value":"done"}` | Compare the document’s captured workflow state with a state ID defined for its type. |
| `{"field":"flagged","operator":"equals","value":true}` | Compare a stored field with a literal of its declared type. Both `equals` and `notEquals` require a value to be present. |
| `{"field":"title","operator":"contains","value":"invoice"}` | Match a case-insensitive substring. Wildcard characters in user input are literal. |
| `{"field":"quantity","operator":"between","value":[5,15]}` | Match the inclusive numeric range. Date ranges use ISO date strings. |
| `{"system":"state","operator":"in","value":["todo","inProgress"]}` | Match either workflow state. |
| `{"field":"due","operator":"dateIs","value":"ThisWeek"}` | Evaluate the UTC calendar week when running the view. |
| `{"field":"due","operator":"inLast","value":[7,"Days"]}` | Match today (UTC) and the seven preceding days. On 19 December 2026 this includes 12–19 December, eight calendar dates. |
| `{"field":"due","operator":"inNext","value":[7,"Days"]}` | Match today (UTC) and the seven following days. |
| `{"field":"description","operator":"lengthGreaterThan","value":3}` | Match text longer than three Unicode characters. The threshold is a nonnegative whole number. |

Both relative ranges include their endpoints. A count of zero matches only today. Date fields use whole days, so 23 hours stays on today and 24 hours reaches the adjacent date. A shift in months uses the last day of the target month if needed. For example, one month back from 31 March 2024 starts on 29 February.

Run `GET /api/workspaces/{workspaceId}/views/run?viewId=openIssues`. URL-encode the view ID when necessary. Use `offset` and `limit` for pagination. The default is 50 rows starting at offset 0, and a page can hold 1–100 rows. The default `scope=active` can be changed to `archived` or `both`. Each response contains `items` and the total number of matches across pages. Quantities sort numerically, text uses PostgreSQL’s C collation, missing sort values come last, and the document UUID breaks ties. Each request reads the active definition, grants, count, and page in one database snapshot.

A caller needs read access to the document type or an individually granted document of that type. Running the view also requires access to every filter and sort field. A missing right returns `403`. If a reference used by the query is readable only for individually granted targets, exclude rows whose reference value the caller cannot read before evaluating any filter branch or computing totals. An unreadable display-only column is omitted from the row. These rules also apply to archived results. [PostgreSQL walkthrough](../api-walkthrough.md#run-a-shared-saved-view)

## A view with partially visible fields

Lukas runs a shared view filtered by *Flagged equals true or Description length exceeds three*, sorted by Description. He can read Flagged on every readable issue. The following issues are active.

| Issue | Document readable | Description readable | Flagged | Description |
| --- | --- | --- | --- | --- |
| A | Yes | Yes | False | Motor |
| B | Yes | No | True | Bearing |
| C | No | No | True | Valve |
| D | Yes | Yes | False | Pin |

The result contains **A**, and the total is **1**. Exclude B before evaluating the filter or sorting, even though Flagged is true. Exclude C at the document boundary. D is eligible for evaluation and fails the filter. A caller with no read access to Description cannot run the view. Apply the same rule when a restricted field is used only for sorting.

## Other observable behavior

With a text field, `{"field":"assignee","operator":"equals","actor":"subject"}` compares against the effective caller at execution. The shipped `myOpenIssues` view combines this condition with the open-state filter.

| Request relative to `/api/workspaces/{w}` | Behavior |
| --- | --- |
| `GET /search?text=rounding` | Search issued document numbers and the document types’ configured `searchFields` for a literal, case-insensitive substring. Return each readable document once. Field matches include an excerpt with its original casing. Set `includeNumber=false` for text fields only. Optional `typeId`, `scope`, `offset`, and `limit` select the type, archive scope, and page. |
| `GET /documents/by-number?number=ISS-1` | Return document metadata under current read permissions. The issued number remains valid after a prefix change. An inaccessible or unknown number yields `404`. |
| `GET /views/export.csv?viewId=openIssues` | Stream the matching view in sort order. Each row requires current read and `export` grants. The first line contains metadata and visible configured columns. Read access is rechecked before each new row, including when scope is `archived` or `both`. |

In the browser, open **Workspace search** in the workspace navigation. A search sends `includeNumber=true` to the text search endpoint. Numbers and configured text fields use the same type, scope and permissions. For example, `iss-1` matches `ISS-1` and `ISS-10`. An exact number match appears first and counts once, including when its title also matches. Select a result to preview it, then choose **Open record**. **Return to search** restores the query, filters, page and selection and checks access again.

**Search this collection** keeps the selected type, published or private filters, sort order and archive scope. The optional `text` query parameter on `GET /views/run`, `POST /views/query`, `GET /documents` and `GET /documents/archive` narrows the authorized selection by number or configured searchable fields before counts and pagination. Clearing the search restores the full collection. A type without searchable fields can still match an issued number.

**Export CSV** appears when the host returns `presentation.canExport` on a published view or a private preset based on one. The download sends the optional `text` and `sortDirection` to `GET /views/export.csv`. The host rechecks access during streaming. The browser builds a download from the response stream. Independent queries have no published view ID and do not offer this action.

The example’s `issue-exporters` group adds export permission to a reader. CSV output uses UTF-8, CRLF line endings and double-quoted cells. The header, candidate IDs and their order are fixed when the request opens. A changed sort value cannot cause a duplicate. Newly matching records appear on the next export. The host checks the active view, current values and permissions for the remaining IDs. If a record stops matching, it is skipped. Removing the view or revoking permission to run the export ends the stream after its last authorized row. [Search and live export tests](../../OpenKern.Tests/SearchAndExportTests.cs)

PostgreSQL sorts the authorized IDs once and retains them in a held cursor for the request. The host loads at most 100 records at a time by workspace and document ID. Direct grants and conditional read rules are evaluated in SQL. Before sending a prefetched row, the host checks the current database snapshot. A change causes the unconsumed portion of the batch to be read and authorized again. This check costs a database round trip per prefetched row and can trigger extra reads even for unrelated writes. A download uses one database connection until the stream ends. Size the connection pool and PostgreSQL temporary storage for concurrent downloads. [Batch and permission tests](../../OpenKern.Tests/ExportBatchTests.cs)

| Capability | Acceptance scenario |
| --- | --- |
| Shared and private views | Save *My open issues* in the definition and run it as two assignees. Each sees their own eligible issues. A private view is stored client-side and scoped to the user and workspace. |
| Archive scope | Search or run a view without specifying scope and return active records. Explicitly selecting archived records or both scopes includes the requested eligible records under current permissions. |
| Text search | Configure Description as searchable. Put the same phrase in a visible Description, a hidden Description, and a field outside the searchable set on three different issues. Only the first match and its visible excerpt are eligible. |
| Number lookup | Look up an immutable issue number before and after a type-prefix change. An authorized caller can resolve the same document. A caller lacking document access receives no matching record. |
| Bulk export | Populate enough visible matches to span two pages. A caller with view access alone is denied export. With the additional export right, stream all eligible rows across both pages in CSV and omit hidden field values. |
| Access changes during export | Revoke the caller’s read permission on a matching record before the stream evaluates that record. Its values must not appear in subsequent output. Later rows reflect record and permission changes during the read. |

CSV preserves business text verbatim. When opening an export in a spreadsheet, import user-entered text columns as text so that the spreadsheet displays their values literally.
