# OpenKern frontend interaction specification

Lukas uses the same frontend to work with issues, check stock, and configure a workspace for his team. The active workspace supplies the document types, labels, fields, workflows, roles, and shared views. The screens below specify the optional frontend. The offline mockup uses sample records and local edits so a reviewer can try a rule or permission without changing a live workspace. [Open the visual reference](../design/frontend-reference.html) · [Compare the mockup with the configuration UI](../design/configuration-comparison.html) · [Product requirements](../requirements.md)

The Configuration Studio specification defines the target interaction for creating and editing workspace elements, including inline appearance, explicit form saves, and proposal review. [Configuration Studio specification](configuration-studio.md)

## Working with documents in the offline mockup

The document workspace specification defines the live form behavior, access decisions, retry and conflict handling, API dependencies, and browser acceptance cases for these interactions. [Document workspace specification](document-workspace.md)

Open **Open issues → New issue**, enter a title, choose a project, and select **Create issue**. The detail opens at revision 1. Follow the Project field to see its incoming issues. Edit the Project on the issue to move it. Select **Start**, then **Close**, enter a Resolution, and choose **Request Close**. Use **Simulate check** to try approval or decline. Expand a revision to see the fields recorded at that point. [Open the document workspace](../design/configuration-studio.html) · [Creation form preview](../design/document-creation.png)

Switch to **Inventory → Stock on hand** for the same interaction with quantities and warehouse references. A counter can create stock and submit a stocktake for approval. The mockup keeps records in this browser for each workspace. **Configuration Studio** opens the local definition draft, while the document screens use the embedded active example. [Open Inventory](../design/configuration-studio.html#documents/inventory/stockOnHand/table)

## Navigation and layout

Keep the same desktop rail on workspace, document, editor, revision history, and snapshot pages. Its height follows the viewport. The workspace picker opens other workspaces or **All workspaces**, where Lukas can choose **New workspace**. **Shared views**, **Private views**, and **Documents** expand to show permitted destinations. **Configuration** opens the settings sections and **Review changes** for people with definition read access. Highlight the current workspace and settings section. Within settings, show the signed-in person, draft name, save status, and which version is live.

Use the light canvas, dark green navigation, bordered panels, and compact cards of the issue board. Use readable text for statuses such as **Check pending**, plus icons and color as secondary cues. At 1100 px and below, the four board lanes wrap to two columns. At 760 px and below, **Navigation** stays at the top and opens a scrollable menu over the content. At 560 px and below, each lane takes the full content width. Settings and preview panels also stack on narrower screens. Provide named controls, visible keyboard focus, and textual validation feedback. On navigation, focus the new heading. When a dialog closes, return focus to its control or the saved item. [Board reference](../design/issue-board.png)

## Working in a shared view

| View | What Lukas sees and can do |
| --- | --- |
| Open issues | Switch between Board and Table. Both show active, readable issues, exclude Done, and sort by title. The board has a lane and count for each workflow state. A card shows its issue number, title, project and assignee when readable, and any applicable status badge. Selecting the card or table title opens the same issue. |
| My open issues | Add **Assignee = me** to the open-issue filter. Keep that filter when changing layout. The summary, rows, lane counts, and footer all describe the same permitted result. |
| Stock on hand | In Inventory, show Warehouse, Product, and On hand, with quantities in descending order. Stock has no workflow and opens as a table. Switching workspaces replaces the navigation and view context. |

Each reference screen identifies the workspace, person, role and dataset. Choose a directory or open a case directly.

| Workspace and dataset | Person and role | What to check |
| --- | --- | --- |
| Issue tracker · Assigned issues | Lukas · Assignee | Three assigned issues occupy three lanes. The cards omit project markers. **Fix invoice rounding** shows the pending move to Done and omits the proposed Resolution. [Lukas’s board](../design/frontend-reference.html#open-board) |
| Issue tracker · Project issues | Maya · Editor | Eight open issues span three projects in this illustrative dataset. Cards carry project markers. Open **Fix invoice rounding** to read the proposed Resolution, “Round once per invoice.” **My open issues** filters to Maya. [Maya’s board](../design/frontend-reference.html#open-board/maya) |
| Inventory · Warehouse stock | Lukas or Maya · Counter | **Stock on hand** shows 50 of 54 records on page one. Save **Low stock first** as a private view sorted by On hand ascending, then use **Next** to see the last four. The private preset belongs to its owner in this workspace and browser. [Stock on hand](../design/frontend-reference.html#stock) |
| Support desk · First definition | Lukas · Admin | Stage the first proposal with its administrator mapping, then activate version 1. [First activation](../design/frontend-reference.html#setup-review) |
| Support desk · Configuration · Portal migration | Lukas · Admin + Editor, Maya · Reviewer + Assignee | Version 2 is blocked until Lukas confirms the state mapping. Maya can inspect the impact on her issue. [Lukas’s proposal](../design/frontend-reference.html#definition) · [Maya’s review](../design/frontend-reference.html#definition/maya) |

The Done lane explains that the view excludes completed issues. Other empty lanes use “No matching issues” so they disclose only the caller’s result. [Workspace directory](../design/frontend-reference.html#workspaces)

**Issue detail and transitions.** Show the issue number, title, current state, and readable fields. Offer actions allowed for the actor in that state. Opening **Close** shows which inputs are required, which are editable, and how to proceed if a required value is missing. For a checked Close, **Request Close** leaves the card in **In Progress** with **Check pending**. The detail shows the requested move and any readable proposed Resolution. The issue is locked until the check finishes. Acceptance commits the move and proposed fields together. A decline or cancellation restores the ability to act on the original record. Dragging a card to a lane opens the transition form. The keyboard-accessible **Move…** link offers the permitted destinations. Both entry points let the caller choose an action if several reach the same lane. The board refreshes the saved view after a move and while a visible card has a pending check. [Closing an issue](workflows.md#closing-an-issue) · [Optional UI milestones](../roadmap.md#optional-ui)

## Creating a workspace

From **Workspaces → New workspace**, Lukas enters **Support desk** and chooses **Create draft**. The guide tracks progress through adding a document type, setting up administrator access, and reviewing the proposal for activation. Type selection carries through to fields, workflow, and rules. **More settings** opens optional configuration during setup. In an existing workspace, each settings section opens directly from Configuration.

| Area | What Lukas configures or reviews |
| --- | --- |
| General | Workspace name. Name edits save as Lukas types. Applied form edits survive a reload in the same tab. **Save proposal for review** saves the draft on the server and **Activate version** publishes a ready proposal. |
| Document types | Display label, stable type ID, number prefix, and appearance. In the example, Issue uses `ISS-` and Project uses `PRJ-`. Renaming a label preserves the ID. |
| Fields | Show label, field type, and validation. For a reference, show its target type. Issue’s **Project** field links to one Project. The Project record preview lists readable incoming issues through that field. |
| Workflow | Choose a starting state. List each transition with its action, source, and destination. Selecting a transition shows its required fields, translations, check before commit, and notification after commit. |
| Roles & permissions | Select a role, inspect all applicable actions and field access, add a grant, and try its effect on sample issues. |
| Field rules | Choose a rule to edit it beside the list or below it on a narrow screen. Preview the wording and worked examples as the values change. Fields and workflow actions open the same inline editor. |
| Review | Summarize each type’s fields, starting state, transitions, and rules. Show role count, administrator mapping, destination bindings, and activation readiness. **Activate version 1** is a separate, permissioned action. |

**Issue workflow.** Start moves an issue from To Do to In Progress. Request review moves it to In Review, where Resume returns it to In Progress. Selecting Close shows In Progress → Done, the Resolution requirement, the external check `issue-review`, and the notification `issue-reporting` sent after commit. [Issue workflow](../design/workspace-workflow.png)

**Project workflow.** Switching to Project shows Name, Project lead, Start date, Target date, and Completion note. It starts in Planning. **Launch** requires Project lead and moves to Active. **Complete** requires Completion note and moves to Completed. **Reopen** returns it to Active. An Issue linked to that Project retains its own state and workflow. [Project fields and linked issues](../design/frontend-reference.html#setup-fields/project) · [Project workflow](../design/frontend-reference.html#setup-workflow/project)

## Editing validation rules

Every rule caption comes from the editor’s selections. For example, from **Issue → Fields → End date**, Lukas opens **After Start date when both are set**, selects **Is after** and **Start date**, and sees “End date must be after Start date when both are set.” Changing to **Is on or after** makes equal dates valid. **Save to draft** updates the field caption, examples, and review summary. **Cancel** preserves the previous rule. [Rule editor](../design/workspace-field-rule.png) · [Field rules and examples](../design/frontend-reference.html#setup-conditions)

| Rule | Editor controls | Example to verify |
| --- | --- | --- |
| Required on save | Choose **Require a value** or **Allow a blank value**. | With Title required, blank fails and a filled title passes. |
| Required on transition | Select the transitions that require the field. | With Close selected, a blank Resolution fails on Close and passes this rule on Start. |
| Date comparison | Choose before, on or before, after, or on or after, and another date field on the same type. | With Start on 10 Aug and End strictly after Start, 11 Aug passes, 10 Aug fails, and a missing date skips the comparison. |
| Quantity comparison | Choose less than, at most, greater than, or at least, and another quantity field on the same type. | With a budget of 8 hours, **Hours spent at most Budgeted hours** accepts 8 and rejects 9. A missing operand skips the comparison. |
| Uniqueness | Select one or more fields. The choice of active records only or active and archived records applies to all uniqueness rules on the type. | External ID can be unique alone. Project and Title can be unique together, allowing the same title in another project. Skip incomplete keys. An empty field selection or duplicate rule prevents saving. |
| Reference rules | Select eligible target states and what happens when a linked target is deleted. | Selecting To Do, In Progress, and In Review excludes Done from new links. An empty selection allows any active target. A deletion can require unlinking first or retain a link marked as deleted. |

## Creating conditions and grants

**Condition library** lists each condition’s name, expression, document type, and **Used by** policies. **New condition** opens an editor below the list for a name, type, and **Field → Operator → Value**. **Save condition** updates the list. **Cancel** discards the edits. The reference offers **Equals** and **Does not equal**. Boolean fields offer True or False, text fields accept text, and a subject field offers Current user. Editing a saved condition updates every draft use. Keep the type fixed once a policy uses the condition. [Condition library](../design/frontend-reference.html#setup-reusable)

The Close policy preview demonstrates four independent decisions. **Caller is the assignee** compares Assignee subject with Current user. It can grant Read Issue to the Assignee role, restrict Edit Resolution for an editor, and restrict Run Close for someone with that grant. **Issue is flagged** compares Flagged with True and makes Resolution required when validating Close. In **Try Close as Lukas**, toggle assignment, Flagged, and whether Resolution is filled. Show the resulting **Close unavailable**, **Resolution required**, or **Ready to request Close** with its reason. [Preview Close policy](../design/frontend-reference.html#setup-rule-preview)

**Roles & permissions** shows the selected workspace role, its mapped identity group, the grant count by scope, and both granted and ungranted actions. Let Lukas compare an action across roles. Keep the distinction between managing role permissions and assigning roles visible. [Permission browser](../design/workspace-permissions.png)

| Scope | What to show |
| --- | --- |
| Issue actions and Project actions | Create, read, edit fields, read revision history, export CSV, archive, restore, redact archived values, and delete archived documents. The Issue example also lists cancellation of a pending transition. Conditional reads identify the relationship, such as **Assigned to caller**. |
| Issue transitions and Project transitions | List actions from each type’s workflow with source and destination. **Add grant** asks for document type, action, and **Only when**. Offer **Always** and saved conditions for that type. For an existing grant, **Edit** changes its condition. |
| Workspace actions | Show permissions for roles and assignments, document read grants, definition read and edit, applying migrations, workspace history, destinations, delivery read/retry/skip, and requesting or executing a field purge. |
| Field access | Show separate Read and Edit columns in the context of a type and state. Distinguish **No grant**, conditional access, and **Target read required** for a reference. On records, omit hidden fields and mark visible, noneditable fields **Read only**. |

To verify a grant, choose **Assignee → Add grant → Issue → Run Close → Caller is the assignee**. Saving updates the count and explains who can run Close. **Try on issue board** lets Lukas compare the draft as Assignee with Maya as Editor. A direct read grant can expose an issue assigned to Iris while its Close action stays hidden from Lukas. If Lukas may close his own issue but can only read a required, blank Resolution, show the value as read-only, disable **Request Close**, and explain that an editor must fill it. If the required input is hidden, give a reason that preserves field confidentiality. [Draft board](../design/frontend-reference.html#setup-grant-board) · [Read-only Resolution](../design/read-only-resolution.png) · [Access decisions](access.md#decision-rule)

## Acceptance walkthrough from a blank Issue

1. Lukas chooses **Start with a blank Issue**. The field list is empty. He adds **Flagged** as Boolean and **Resolution** as Text. A duplicate field name is rejected. [Blank Issue](../design/frontend-reference.html#blank-issue)
2. In **Condition library**, he names a condition **Issue is flagged** and chooses **Flagged → Equals → True**. **Matches when** previews the expression. [Condition builder](../design/issue-condition-builder.png)
3. In **Close rule**, he chooses **Require field → Resolution** and **Required when → Issue is flagged**, then **Save and preview**. If the draft lacks a text field, offer **Add field**. [Close rule](../design/issue-close-rule.png)
4. **Assignee preview** shows two In Progress issues assigned to Lukas. Here he can edit Resolution and run Close. The examples use an immediate transition and can be reset. [Assignee preview](../design/assignee-close.png)

| Flagged | Resolution | What Lukas sees |
| --- | --- | --- |
| On | Blank | **Required**, guidance to enter Resolution, and a disabled **Close issue** button. |
| On | Filled | Close becomes available. Submitting shows Done and the entered Resolution. |
| Off | Blank | **Optional** and an enabled **Close issue** button. Submitting shows Done and **Left blank**. |

## Reviewing definition changes

For an existing workspace, show the active version, proposed version, overall readiness, and affected records visible to the reviewer. In the example, version 2 replaces **In Review** with **Awaiting Approval** and changes the End date comparison from strictly after Start date to on or after it. Show **Activation blocked** until the replacement state is selected and the mapping confirmed. Show each visible issue’s number, title, and mapping status. A reviewer can open **View rule** to compare **Current rule** and **Proposed rule**. Without edit permission, the dialog says **View only**, explains whom to ask, and offers **Done**. Readiness and permission to activate are separate. [Definition preview](../design/frontend-reference.html#definition)

Use current live permissions for rows, counts, and diagnostics. A configuration-only reviewer can see a blocked proposal without learning which hidden record or field blocked it. An authorized operator explicitly applies a ready proposal. Until it succeeds, board users continue to see the active version. [Migration preview access](access.md#migration-preview-access) · [State replacement](workspaces.md#replacing-a-state-in-a-live-workspace)

## Appearance and translations

**Appearance** opens an element picker for the current workspace. Include workflow states, workspace and type symbols, project markers, people, navigation and layout icons, and status badges where they appear. Changing Color or Icon updates a sample. **Use default** previews the original appearance, **Apply to preview** updates occurrences of the element in this workspace, and **Cancel** discards the pending choice. Keep the text label and accessible name when the symbol changes. [Appearance dialog](../design/workspace-appearance.png)

**Translations** opens from a workflow action. For Close, show the English source read-only and an editable German label. The installation can enable LibreTranslate or DeepL. When Lukas requests a suggestion, show the provider’s name and its wording, such as **Schließen**. **Use suggestion** copies it into the editable field. Manual entry also works when suggestions are off or unavailable. [Workflow and translations](../design/frontend-reference.html#setup-workflow)

**Review translation** compares **On the German board now** with **After publishing**. **Edit wording** returns to the draft and **Cancel** discards it. An editor can submit the reviewed wording in a proposal. **Publish translation** requires permission to apply that proposal. [Provider and publishing behavior](workspaces.md#review-a-translation-suggestion-for-close)

**German board acceptance.** Before publication, a missing German Close label displays **Close**. After publication, an eligible assignee sees **Schließen**. **In Review** still appears in English if its German entry is missing. Resolve each label independently through the requested language, its parents, the workspace default and its parents, then the source label. Keep issue titles and entered values as authored. The editor’s language preview offers **Only missing** and links back to the relevant label. Changing language preserves action IDs and permissions. [German board preview](../design/frontend-reference.html#setup-language-board)

## Delivery boundary

The screen-by-screen review maps the live board to its API and records the remaining workspace setup decisions. [Backend readiness for the frontend screens](frontend-backend-readiness.md)

The first UI milestone covers working in shared views. Workspace setup and proposal review form the configuration milestone. The kernel persists reusable conditions and appearance overrides in versioned proposals and evaluates effective actions for each record. The production UI can read those results for the board and edit draft definitions for the configuration screens. The offline reference uses local fixtures for the role switcher and resettable examples. [Reusable conditions and effective actions](access.md#reuse-a-condition-for-reads-edits-and-close) · [Workspace appearance](workspaces.md#saving-workspace-colors-and-icons) · [Delivery roadmap](../roadmap.md#optional-ui)
