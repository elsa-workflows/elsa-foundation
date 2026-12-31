# Building a module UI

For route navigation, render `StudioShellBreadcrumbs` with the ancestor items and current label.
Pass it as the `breadcrumbs` of the page, which shows the trail above its title. Use `StudioBreadcrumbs` for local
navigation such as moving between graph scopes.

Use `@elsa-workflows/studio-ui` for page composition and controls. The package has
no router, query client, SDK provider or host-service requirement. Keep your data,
permissions, navigation and mutations in your module. The visual rules are in the
[UX design spec](ux/design-spec.md); colors, type and spacing come from the [design tokens](design-tokens.md).

## Imports and styles

Declare `@elsa-workflows/studio-ui` and React as dependencies following the existing
[module development setup](../README.md). Installed modules resolve the public UI
package through the host import map. The Studio host loads its styles once; modules
must not copy host CSS or import a sibling module's private stylesheet.

A standalone host loads the public stylesheet once:

```tsx
import "@elsa-workflows/studio-ui/styles.css";
```

`styles.css` includes the design tokens, component styles and disclosure styles. Use `tokens.css` alone only
when building your own controls. [Outside Studio](design-tokens.md#outside-studio) describes how to set the mode
and the brand color. Code editor and workflow consumers additionally load those packages' public `style.css`
exports.

## Form fields

Scalar form editors use `StudioField`. Its caption stands above the control in every mode;
help and validation stay below the control and out of its accessible name. Keep native value,
change, blur, ref, required and disabled properties on the control:

```tsx
<StudioField label="Endpoint" description="Use an absolute URL" error={error}>
  <input value={endpoint} onChange={event => setEndpoint(event.target.value)} disabled={saving} />
</StudioField>
```

A single native child is associated automatically, including one inside a native wrapper.
Caller IDs and existing descriptions are preserved. Checkboxes/radios, search controls, table
cells, file pickers and rich editors retain their own semantic presentation. Multiple individually
labelled controls form a real group; do not wrap several controls in a single HTML label.

Use `StudioFormField` for an explicit native-control contract or adornments:

```tsx
<StudioFormField label="Credential" trailing={<button type="button" onClick={retry}>Retry</button>}>
  {attributes => <input {...attributes} value={credential} onChange={updateCredential} />}
</StudioFormField>
```

Inline errors are described by the focused control. Use `errorRole="alert"` when the editor owns the error announcement; omit it when a form summary already announces the same error.

The shell does not disable adjacent actions. Set their disabled state explicitly. For opaque
contributed editors, pass `controlId` to `StudioField` and forward that ID plus
`data-studio-field-control=""` to the actual native control. The shared component does not clone
inside arbitrary React components. Setting, property and expression editor contributions may opt into
`presentsField: true` when they own the shared field and descriptor caption; omitted values retain
legacy host captions. Opt in only when every inline state retains that field and caption. Keep
editor metadata, validation reporting and domain behaviour intact.

When a host supplies actions around an opaque scalar editor that owns one shared field,
`StudioFieldAdornmentProvider trailing={actions}` places those actions in the field's existing
adornment area. This keeps them beside the value when captions wrap or validation appears.
Editor-owned trailing actions are retained; the supplied actions do not propagate into nested
fields or popovers. Collection editors and contributors without field ownership retain their
existing host action placement. With `labelHidden` the host shows the label itself, and the field
keeps it for assistive technology only.
With `errorId` the host shows an error itself, and the field refers to
that element and marks its control as invalid.
Registered host editors also import their field from `@elsa-workflows/studio-ui`, externalized
through the host import map, so host and module editors share the same action context at runtime.

Do not override field borders with module card styles; colour, radius and typography
continue to use the design tokens.

## Contextual refresh

The shared `StudioPageHeader` owns the `studio.page-header.refresh` Slot. Supply a
`StudioRefreshContribution` through its `refresh` prop; omit it on views that cannot
refresh. The header shows it as an icon button before the page's other actions. A page
with its own toolbar instead of the header renders `StudioRefreshControl` first in it.
Do not add a separate refresh button or reload the workspace.

```tsx
<StudioPageHeader title="Orders" refresh={{
  id: `orders:${context.baseUrl}`,
  label: "Refresh orders",
  onRefresh: refreshOrders,
  refreshing: loading,
  autoRefresh: true,
  active: workspaceTab?.active ?? true,
  disabled: saving
}} />
```

The Contribution's `id` identifies the view/backend: changing it resets the control
to Manual. `label` is the button's accessible name and tooltip, so name
the target: "Refresh orders". Return the complete request
promise from `onRefresh`, or report its lifetime through `refreshing` for effect-driven
requests. Preserve local filters, paging, selection and edits in that callback, and
retain existing results during refresh where safe. Authorization failures must still
remove protected data. `buttonRef` optionally preserves focus-return targets.

`autoRefresh: true` opts into the split-button interval menu; it is never assumed.
The initial mode is Manual, with 15-second, 30-second, 1-minute and 5-minute options.
The shared control prevents repeated clicks/overlapping refreshes and pauses polling
while the document is hidden, `active` is false, or the Contribution is disabled or
refreshing. Pass workspace-tab activity explicitly; this UI package does not require
an SDK provider. Intervals are view-local and not persisted. A page that polls by itself passes `intervalMs` and
`onIntervalChange`, and owns the timer; `intervals` replaces the choices in the menu.

## Module stylesheet loading

Use the shared `defineModuleConfig` for installed module builds. It emits an ESM
`module.js`, content-hashed CSS and `entry-styles.json` (version 1 with an ordered
`styles` array). The host loads only the entry's static CSS closure; Vite loads
route and renderer CSS with their deferred chunks. Keep a renderer's stylesheet
import at its rendering boundary to avoid downloading it on unrelated list pages.
The build guard requires application-mode ESM output and `cssCodeSplit` so deferred
CSS is loaded automatically. Preserve the generated contract and all emitted
chunks/styles in the module's static web assets.

An explicit empty `styles` array is valid. Invalid contracts disable that module
with a diagnostic. Modules built before this contract retain the host's numbered
`module.css`, `module2.css`, … fallback. New builds also retain these aliases for
older hosts, which continue loading all styles eagerly. The generated manifest explicitly sets `stylesHaveContentHashes` so the loader keeps
those exact URLs and Vite can reuse entry styles when opening a deferred route.
Legacy and imperative custom manifests omit that optional flag and retain module-version
cache busting regardless of their stylesheet names. Only opt in when every listed
stylesheet URL contains an immutable content hash; names alone do not establish that guarantee.

## A collection page

A page that lists one kind of resource uses `StudioCollectionPage`. The module supplies the data
and the actions. The page supplies the layout, the button and state texts, the loading, empty,
no-match and error states, and the phone layout, so every module's list looks and behaves the same.

```tsx
import { Server } from "lucide-react";
import { useStudioPagedCollection, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { StatusChip, StudioCollectionPage, useStudioListSearch } from "@elsa-workflows/studio-ui";

type Service = { id: string; name: string; endpoint: string; healthy: boolean };

export function ServicesPage({ context, navigate }: { context: StudioEndpointContext; navigate(path: string): void }) {
  const [search, setSearch] = useStudioListSearch();
  const services = useStudioPagedCollection(["services", context.baseUrl, search], (cursor, signal) =>
    context.http.getJson<{ items: Service[]; next?: string }>(`/services?${new URLSearchParams({ search, after: cursor ?? "" })}`, { signal }));

  return <StudioCollectionPage title="Services" description="The services your workflows call."
    resource={{ singular: "service", plural: "services" }} getKey={service => service.id} {...services}
    search={{ value: search, onChange: setSearch }}
    create={{ onCreate: () => navigate("/services/new") }} onOpen={service => navigate(`/services/${service.id}`)}
    empty={{ icon: <Server size={20} />, description: "Add a service to call it from a workflow." }}
    columns={[
      { id: "name", header: "Name", render: service => service.name },
      { id: "status", header: "Status", kind: "status", render: service =>
        <StatusChip tone={service.healthy ? "success" : "danger"}>{service.healthy ? "Healthy" : "Down"}</StatusChip> },
      { id: "endpoint", header: "Endpoint", priority: "low", render: service => service.endpoint }
    ]} />;
}
```

`useStudioPagedCollection` loads the list, also when the server returns it in one part. It supplies `items`,
`loading`, `error`, `onRefresh` and `paging`, ignores the answer to an earlier request, and hides the items once the
user lost access to them. A user who opens an item and comes back sees every part they had loaded, and the page puts
the focus on that item again. `useStudioListSearch` keeps the search in the address, as `search`, so Back returns to
it too. A breadcrumb does as well, if its item has an `href` and `renderLink` follows it. Put everything that selects
items in its key, the search and filters together as the last part: the items stay while a new search loads. A change
to another part, such as a folder or view, starts with an empty list. The page itself doesn't depend on
`useStudioPagedCollection`: a module that loads its data in another way passes the same props.

| Prop | Use it for |
|---|---|
| `kind: "status"` on a column | The state of the item. It stands below the name on a phone. |
| `kind: "number"` on a column | Amounts, aligned right. |
| `priority: "low"` on a column | Details that may disappear when the list is narrow. Show them after opening the item. |
| `detail` on the first column | A quieter second line under the name, such as a description. |
| `optional` on a column | A column that only some users need. The page lists it in a Columns menu beside the filters; keep the choice yourself, for example in the address. |
| `filters` | Exact choices such as a type or status, as `options` (rendered with `StudioToolbarSelect`; single-option empty dropdowns hide automatically while unfiltered). Use `input` for a value the user types, such as an ID or a date, and `control` for a picker of your own. Mark filters that few users need `advanced` to place them behind the inline `Filters` trigger button (with active-count badge when set). Active `options` and `input` filters automatically appear in `StudioActiveFiltersBar` as removable chips; supply human-readable chips for custom `control` filters via `activeChips`. Let the server apply them, so that they cover every item and not only the loaded ones. |
| `activeChips` | Additional removable filter chips rendered alongside auto-derived `options`/`input` filter chips in `StudioActiveFiltersBar` (for example custom `control` pickers, tag rules or sidebar selections). Clearing from `StudioActiveFiltersBar` resets filters and chips while preserving search text. |
| `toolbarEnd` | Presentation and persistence controls (such as Sort or a `StudioToolbarMenu` for Saved views) placed at the trailing end of the toolbar, separated from narrowing filters. |
| `secondaryActions`, `manageItems` | Header actions placed to the left of the rightmost primary CTA (`create`): use `secondaryActions` for secondary buttons (e.g. Import) and `manageItems` for a `Manage` overflow menu (`Manage tags`, `Manage saved views`). |
| `breadcrumbs` | Optional inline breadcrumb trail rendered inside `StudioPageHeader` above the title. |
| `advancedFilterLabel`, `advancedOpen`, `onAdvancedOpenChange` | Customize the inline advanced-filters trigger label (default `"Filters"`) or control its open state. |
| `views` | Two to five named parts of the list, such as "Mine" and "All", rendered as underline tabs above the toolbar (or `variant: "segmented"` when needed). Start with the first one, and keep the search and filters when the view changes. Give a view an `empty` text when having no items means something, such as "No runs need your attention right now." |
| `aside` | A part of the list chosen from a tree or a longer list, such as a folder or tag sidebar built with `StudioOrganizeSidebar` and `StudioOrganizeSection`. `content` gets a function that closes the panel on a small screen: call it when the user has chosen. Use `filters` for a few exact choices. |
| `rowActions` | The actions on one item, such as `{ id: "delete", label: "Delete", destructive: true, onSelect: remove }`. The page keeps the keyboard focus in the list when an action removes the row. |
| `selection` | Acting on several items at once, such as deleting them. `actions` gets the selected items and returns the buttons for them. Clear the selection when the search, filters or view change, so that nobody acts on items they no longer see. |
| `empty` | What the user sees when nothing exists yet. The title defaults to "No … yet"; give your own only when the list is empty for another reason, such as a server that is not connected. |
| `errorState` | A failure that needs its own words or its own way out, such as an expired page of results. Without it, `error` shows the standard message. |
| `getRowLabel` | The accessible name of a row that opens, when its cells don't name the item. |
| `paging` | A list that the server returns in parts: the total if the server tells it and, while there is more, `onLoadMore`. Append the next items to `items`, and load as many parts again on a refresh. |
| `truncated` | The server returned only the first items and has no next part. |
| `incomplete` | Something beside the items could not be loaded, such as the tags to filter by or what the user may do. The list still works. Don't use `notice` for this: a failed action would replace the message without scrolling to it. |
| `notice` | Feedback on the last action on an item, above the list. The page scrolls to it when it appears, so name the item and leave `notice` out while there is none. Clear it when the next action starts, or a second failure stays out of view, and when the search, filters or view change. |
| `create.disabled` | Creating is allowed, but can't start yet. |
| `search.inputRef` | Moving the focus to the search, for example after a dialog closes. |

Show a date in a list with `<StudioTimestamp format="short" />`, such as "Today, 8:53 PM". Its tooltip has the seconds and
the UTC offset. Use `date-time` where the exact time matters, such as on a detail page.

Without the hook, keep the last good items while a refresh fails: the page then reports the error above them.
Clear the items when the user lost access to them: `useStudioListError` tells for a React Query result, and forgets what was loaded before.
Apply a successful action to the local items before refreshing, so that a failed refresh can't show the old state. Offer only what the user may do. `useMay` from the SDK tells it with the permission that the server asks for, wildcards included:
`const may = useMay();` and `create={may("services:manage") ? { onCreate } : undefined}`. Leave out row actions and `selection`
in the same way: a row without actions has no menu. Let the empty text say which access is missing. When the server decides per item, follow its answer instead.
The server still checks every request.
The [Weather sample](../../modules/Samples.WeatherForecast/studio/Elsa.Studio.Samples.WeatherForecast/Client/src/module.tsx)
is the smallest complete module, and Connections adds search, creation and details.

The page has no sorting yet.

## A detail or settings page

A page about one item, or about one group of settings, uses `StudioDetailPage` with one
`StudioPageSection` for each topic. Sections stand below each other, so everything can be found by scrolling.

```tsx
import { useState } from "react";
import { StudioDetailPage, StudioField, StudioPageSection } from "@elsa-workflows/studio-ui";

export function RetentionPage({ savedDays, onSave }: { savedDays: string; onSave(days: string): Promise<void> }) {
  const [days, setDays] = useState(savedDays);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  async function save() {
    setSaving(true);
    setError(null);
    try { await onSave(days); }
    catch { setError("The retention could not be saved. Check your connection and try again."); }
    finally { setSaving(false); }
  }
  function discard() {
    setDays(savedDays);
    setError(null);
  }
  return <StudioDetailPage title="Retention" subject="retention settings" description="How long finished runs are kept."
    save={{ dirty: days !== savedDays, saving, error, onSave: save, onDiscard: discard }}>
    <StudioPageSection title="Finished runs">
      <StudioField label="Days to keep"><input value={days} onChange={event => setDays(event.target.value)} /></StudioField>
    </StudioPageSection>
  </StudioDetailPage>;
}
```

| Prop | Use it for |
|---|---|
| `save` | A page with fields that are saved together. Omit it for a page that only shows data, or whose choices apply at once, such as Appearance. |
| `loading`, `error`, `onRefresh` | The same as on a collection page. Pass the sections as soon as there is something to show. Save waits until `loading` ends. |
| `status` | The state of the item, as a `StatusChip`. |
| `actions` | Actions on the whole item, beside the title. A section has its own `actions` and `description`. |
| `breadcrumbs` | The way back to the list, as `StudioShellBreadcrumbs`. |
| `notice` | Feedback on an action that isn't a save. The page scrolls to it when it appears. |

A section that lists entries, such as package feeds, shows them in a `StudioSectionTable`. It takes the `items`,
`getKey`, `columns` and `rowActions` of a collection page, and its rows stack on a phone in the same way.

Saving keeps the user on the page. After a successful save, let `onSave` confirm it with `api.notifications.notify`.
On a page with `save`, when a value prevents the save, pass that field's `error` to its `StudioField`: the page then moves the focus to the first such field.
The breadcrumb leads back to the list. Call `useStudioUnsavedChanges({ dirty, saving, dialogs, subject })`
of the SDK in the page: every way out, the breadcrumb included, then asks before it discards changes. The [secret page](../../modules/Secrets/studio/Elsa.Studio.Secrets/Client/src/SecretEditorPage.tsx)
shows the parts together.

## An editor page

A screen on which the user builds something, such as a form, uses `StudioEditorPage`. It fills the window and keeps the
name, the save status and the primary action at the same place in every editor. `StudioEditorWorkspace` lays out a
canvas between two side panels, which the user can resize, collapse and maximize.

```tsx
import { useState } from "react";
import { StudioButton, StudioEditorPage, StudioEditorWorkspace, StudioField } from "@elsa-workflows/studio-ui";

export function ChecklistEditor({ name, savedSteps, onPublish }: { name: string; savedSteps: string[]; onPublish(steps: string[]): Promise<void> }) {
  const [steps, setSteps] = useState(savedSteps);
  const [selected, setSelected] = useState(0);
  const [busy, setBusy] = useState(false);
  const publish = async () => { setBusy(true); try { await onPublish(steps); } finally { setBusy(false); } };

  return <StudioEditorPage title={name} subject="checklist" activeView="designer"
    primaryAction={{ label: "Publish", busyLabel: "Publishing…", busy, onAction: publish }}
    issues={steps.flatMap((step, index) => step ? [] : [{ id: `${index}`, message: `Step ${index + 1} needs a text.`, onSelect: () => setSelected(index) }])}
    views={[{ id: "designer", label: "Designer", content: <StudioEditorWorkspace storageId="checklist" canvasLabel="Checklist"
      palette={{ title: "Add", content: <StudioButton onClick={() => { setSteps([...steps, ""]); setSelected(steps.length); }}>Step</StudioButton> }}
      inspector={{ title: "Step properties", content: steps.length ? <StudioField label="Text"><input value={steps[selected]}
        onChange={event => setSteps(steps.map((step, index) => index === selected ? event.target.value : step))} /></StudioField> : null }}>
      <ol>{steps.map((step, index) => <li key={index}><StudioButton aria-pressed={index === selected} onClick={() => setSelected(index)}>{step || "New step"}</StudioButton></li>)}</ol>
    </StudioEditorWorkspace> }]} />;
}
```

| Prop | Use it for |
|---|---|
| `subject` | What is being edited, in lower case. The page words its messages with it. |
| `breadcrumbs` | The way back to the list, before the name. The name is the last step, so leave out `current`. |
| `save` | What happened to the last edits: `saving`, `saved`, `unsaved`, `failed` or `conflict`. The page shows the text and the button that helps; `saved` is only a check mark, with the time in its tooltip. Save edits by yourself after a short pause, and pass `save` to `useStudioUnsavedChanges` too, so that leaving saves the last one. A failure can show more below its message through `detail`, such as a trace id. |
| `status`, `live` | The state of the draft as a `StatusChip`, and which version is in use. Leave `live` out while nothing is published. |
| `primaryAction` | Publishing. `disabledReason` says why there is nothing to do. `options` turn it into a split button with other ways to do the same. While there are errors in `issues`, the button and its options open the list of issues instead. A `disabledReason` stops only the button: set `disabled` on options that can't run either. |
| `secondaryAction` | Trying the item out, such as a test run. It has the same fields as the primary action, but errors don't stop it. |
| `history` | Undo and Redo. |
| `issues`, `checking` | Everything that is wrong now. `onSelect` brings the user to the problem, also when it is in another view; leave it out when there is no such place. `detail` adds a line on where it is and what to try, and `fix` a button that corrects it at once. After the server refused something, open the list with `showIssues()` on the `ref` of the page. Pass an empty list when all is well: without it there is no status bar. An issue with `tone: "warning"` doesn't stop the primary action. Set `checking` while the server still looks, or to a text that says what the check waits for, such as "Save to check for issues"; the primary action stays available, so the server has to check again. |
| `views` | The tabs. `count` shows how many items a view holds, also when there are none. A view is mounted when it is first opened and keeps its state while another one is shown. |
| `menu` | The less used actions on the whole item. |
| `loading`, `error`, `onRetry` | Loading the item. Leave the other props out until it is there. |
| `notice` | Feedback on an action that isn't a save, such as a failed publish. |

On a phone, buttons below the canvas open the panels as a sheet. Give the workspace a `ref`: call `revealInspector()` when the
user selects something with the pointer, and `focusInspector()` when they do so with the keyboard or through an issue. `showCanvas()`
closes the sheet and restores a maximized panel. For news that the user did not ask for, such as a test run that started, call
`openInspector()`: it opens the right panel and leaves the focus where it is.

The right panel can have `tabs`, `activeTab` and `onSelectTab` instead of `content`. Their content is mounted when the user first
opens the tab and then kept, also when the user selects something else: give it the ID of the selection as its `key`. A
tab's `count` shows how many items it has, also when there are none. `subject` puts the name of the selection at the top of the panel,
`menu` holds the less used actions on it, and `notice` shows what matters on every tab. Leave the
`palette` out when the item can't be changed. The
[task form editor](../../modules/UserTasks/studio/Elsa.Studio.UserTasks/Client/src/FormDesigner.tsx) shows the parts together.

## Page parts

Build a page from these parts only when no template fits.

The host owns the main landmark and outer content gutter. `StudioPage` is a section,
not a second main landmark or a whole-page card. Use a page title, short description
and at most one filled primary header action. `headingLevel={2}` is available when
the embedding surface already supplies an h1; use `headingLevel={3}` on its
`StudioResultState` to keep feedback below that title. Icons and eyebrows are optional;
they should add information rather than repeat navigation.

`StudioCollectionToolbar` wraps controls and retains native Tab order. Put search
first, followed by domain filters. Collection search updates results as the user types,
without a Search submit button. Label every control. For compact single-row toolbar dropdowns
and menus bound to `--studio-control-height` and `--studio-radius`, use `StudioToolbarSelect`
(`Label: Value ▾`) and `StudioToolbarMenu` (`Label ▾` or `Label: Value ▾`, with `align="end"`
on right-aligned triggers) instead of stacked `StudioField` wrappers. Render removable filter
pills with `StudioActiveFiltersBar`, and compose left-hand organization panels (such as Folders
and Tags) with `StudioOrganizeSidebar` and `StudioOrganizeSection`. For an exclusive filter, use
`studio-filter-group` on a named `role="group"` container with native buttons and
`aria-pressed` for the current choice. A native table plus
`StudioTableContainer` and `studio-table` is the smallest collection recipe. Give
scrolling regions an accessible name and keyboard focus. `StudioDataGrid` provides
selectable rows; existing ARIA tables can use `studio-collection-table` for the same
visual recipe while retaining their column geometry and interaction code.

For parts of a page that aren't a list or a field:

- `StudioActionCard` in a `StudioActionCardGrid` leads to a page or a task. Say in its `description` why it is `disabled`.
- `StudioChoiceCardGroup` offers a few exclusive choices that need a description or a picture. Use a select for plain names.
- `StudioCombobox` is a text field that offers common values and also takes any other text. Use a select where only the listed values are valid.
- `StudioFileDropzone` takes files by dropping or browsing. It reports files of the wrong type or size to you instead of adding them.
- `StudioCodeChip` shows a short technical value, with a copy button when you give it `copyValue`.
- `StudioStickyActionBar` shows Discard and Save while a page has unsaved changes. `StudioDetailPage` already has it.

To let users make columns wider, keep the widths with `useStudioColumnWidths("my-table", { time: 86 })`, set its
`style` on the table, use `var(--column-time)` in `grid-template-columns`, and render the header with
`StudioResizableColumnHeader`. It handles the pointer and the keyboard, and the browser remembers the widths. Leave one column
flexible and the gap 10px or wider, because the handle stands in it.

Use `studioRowInteraction` on rows that open or select a resource. It provides
whole-row hover, keyboard focus and activation with Enter or Space. Keep native
links and buttons for distinct actions. Once the whole row opens with a pointer and
with Enter or Space, remove name and Details buttons that duplicate that action. Tables used for display and rows with no default
destination can keep their existing controls.

Show a menu for a right-click with `ContextMenu`, rendered only while it is open. Give it the
element or the place of the pointer. Listen to `contextmenu`, which a browser also sends for
the Menu key and Shift+F10, and offer each action in a visible place too.

## States and behavior

- On pages without a template, use `SkeletonRows` for initial loading, `StudioResultState` for an empty collection,
  no matches or initial request failure, and `StudioAlert` above retained results for
  refresh failures. Do not present stale rows as fresh or actionable if their scope changed.
- Keep denied access, unsupported capability, empty data and failed requests distinct.
  Clear identities and counts when access is lost. Never render a secret value in a list.
- Use `StudioCollectionFooter` for counts and pagination. Say loaded/shown/total
  accurately in `summary` or in existing children. Use `pageSize={{ label, value, sizes, onChange }}`
  for a labelled numeric selector and `loadMore={{ hasMore, busy, onLoadMore }}` for cursor-based
  append actions. The button is disabled while busy or when `hasMore` is false. Keep cursor and
  request state in the module; put custom navigation, such as Previous and Next, in children.
- Use `StudioButton`, `StudioField`, `CopyableIdentifier`, status chips and the
  disclosure kit. Use the injected `api.dialogs` for host confirmation and focus management.
  A shared visual primitive does not grant permissions or implement a mutation.
- Label creation entry points and dialog titles “New …”, for example “New workflow”.
  Use “Create” for the confirm button and the verb “Create” for version actions.
- Label a save action “Save”, including when publication is a separate step.
- Label the action that repeats a failed request “Try again”.
- Add “(required)” to each required field label. Leave optional field labels unmarked.
- Use `StudioButton` with `variant="danger"` for destructive actions: “Delete” destroys a record; “Remove” detaches an item from a list or parent.
- Use `StudioDialog` for module-owned modal forms. Give it a title, optional description and a `StudioDialogFooter` with Cancel first and one primary confirm at the default button size. Pass `onSubmit` to make the body and footer part of the same form. The default width fits a question or a short form. Use `size="wide"` for a form in columns, a table or a review. Do not set another width.
- Use `StudioIconButton` for an icon-only action. Pass one decorative 16px lucide icon and a sentence-case `aria-label`; the label also supplies the default tooltip. Use `variant="danger"` for a destructive icon action.
- Keep embedded editors, diagnostic streams, dashboards and graph workspaces shaped
  for their task. Use the same typography, controls, semantic colors and feedback.
  A docked panel uses `<StudioPageHeader compact>`; the dock gives that header its padding.

Collection layouts should follow Connections and Workflow Definitions: keep the header,
filter toolbar, bordered results and footer separated by the shared page gap. Size the
results to their content rather than stretching a short table to the viewport height.
Use `--studio-control-height` for toolbar disclosures so their summaries align with
buttons, search and selects. Empty collections use `StudioResultState` inside the
results surface, with the create action repeated when permitted; filtered emptiness
instead offers a way to clear the filters. Keep creation in a dialog or a separate
view so the collection and creation form do not compete on the same screen. After
creating a connection, close creation and refresh the collection; open details only
when the user requests them.
Keep resource detail and edit views separate from the collection, following Workflow
Definitions, Templates and Agents; do not render them side by side with the list.

Settings should explain policy differences when they affect the user's selection.
Avoid duplicate summaries of an already visible selection, reserve warning colors
for actionable problems, and let effective-value labels wrap instead of truncating
them while space is available. Add help only where the label and nearby explanation
leave a meaningful question unanswered.

Decide per feedback surface whether it becomes a notification:

| Existing feedback | Becomes |
|---|---|
| Result of a user action (moved, deleted, restored, saved, favorited) | `notify({ level: "success" })` |
| Failed action, validation or field error | stays inline with retry/recovery context |
| Operation progress or a detailed execution/import/publication receipt | stays near the operation; toast a brief completion only when useful |
| Reversible action with existing reversal logic | toast with an `action` |
| Load failure, stale data, required restart or other ongoing condition | stays inline until resolved |
| Autosave or local editing state | quiet inline indicator |
| Loading placeholders (`Suspense` fallbacks) | stays inline |

Publish transient confirmations through the injected `api.notifications` at action completion, not from a render or an effect that can replay on navigation. Do not duplicate them in local success banners. Preserve inline errors, ongoing conditions, detailed receipts and quiet editor indicators.

## Verify a new module

Lint the module with the rules that Studio uses for its own. They refuse raw colors, unknown `--studio-*` variables,
styles on a `.studio-*` class, which is internal to the package, and a raw `<button>`, `<table>` or `<dialog>`.

```js
// stylelint.config.mjs
export default { extends: "@elsa-workflows/studio-ui/stylelint" };

// eslint.config.mjs, after the setup of your TypeScript parser
import studio from "@elsa-workflows/studio-ui/eslint";
export default [/* your parser and rules */ studio];
```

A control that no shared component covers, such as a node on a canvas, disables the rule on its line and says why.

Check each page in a Playwright test. `checkStudioPage` looks at the open page in light, dark and high contrast, at
desktop and phone width, and fails on serious accessibility problems and on a page that scrolls sideways. It needs
`@playwright/test` and `axe-core`:

```ts
import { checkStudioPage } from "@elsa-workflows/studio-ui/testing";

test("the forecasts page follows the design rules", async ({ page }) => {
  await page.goto("/weather");
  await expect(page.getByRole("table")).toBeVisible();
  await checkStudioPage(page);
});
```

Open the state you want to check first: a dialog, an empty list or a failed load is a separate check.

By hand, check 320px width, keyboard-only operation, visible focus, and the
loading, empty, failure and denied states with long labels or identifiers.
Horizontal overflow belongs inside the table or canvas, never on the page.
Validate actual interactions and rendered styles; checking class names alone does
not establish consistency. The Weather sample uses this public recipe without a
module stylesheet, and the standalone React example uses published package imports.

## Delivery acceptance

For visible or interaction changes, use the repository's [Studio UX acceptance](../../docs/contributing/studio-ux-acceptance.md) workflow. Choose an existing reference and observable states before implementation; verify the actual composed host and independently inspect its screenshots. Reuse shared controls and fix recurring defects in their owning primitive. A component fixture or successful build alone does not establish product acceptance.

## Clickable table rows

For a resource row with one default open or inspect action, spread
`studioRowInteraction<HTMLElement>(open)` onto the row and keep its table semantics.
It supplies whole-row hover/focus feedback and Enter/Space activation while preserving
embedded controls, portal content, modified clicks and text selection. Pass no action
when the row is unavailable, stale or disabled. `StudioDataGrid` uses this behavior
automatically when `onSelect` is provided.

Use `studio-row-link` for a compact link to a distinct destination. It is transparent
at rest and gains an accent and underline on hover. Keep real anchors and their native modified-click behavior
when a URL exists. A separate destination (such as an executable's source definition)
remains its own named link. Tables with multiple commands and no clear default action
keep explicit controls rather than making the entire row run a command.

## Navigation and focused editors

Set `featureAreas.nav.icon` to the module's icon component; the feature-area registry
forwards it to the shell, including child entries. Use a recognizable domain icon
rather than relying on the shell's fallback icon.

In form editors, lead with required authoring work and group optional settings in an
advanced disclosure. Reveal that disclosure when a saved or local field needs
correction. Represent provider-fixed values as readable facts while retaining exact
focus targets for diagnostics. Validation surfaces should have one heading and one
severity summary; keep server rejection distinct from the severity of its messages,
and place background explanations behind a help disclosure.

Reusable activity editors put Designer, Inputs, Outputs and Outcomes in the main tab
row, with collection counts. Show only the active collection and its provider
mappings; retain mounted default editors so tab changes never discard unapplied
text. Diagnostic links select the matching collection before focusing the exact
member or field. Provider boundary editors can use the optional `contractSection`
prop to show the corresponding output or outcome mappings.

## Navigation

Studio has five areas: Home, Build, Operate, Library and Settings. The user picks an area, then one of its pages.
An extra module adds a page to one area, so the other areas stay as short as they were. Give every top-level entry
the `placement` of its area. There is no default: an entry without a placement has a route but isn't in the
navigation, and an unknown placement stops the module from loading.

| Placement | Area | What belongs there |
|---|---|---|
| `home` | Home | The shell's Home. |
| `build` | Build | Making things: workflows, agents, decisions. |
| `operate` | Operate | What is running, and who works with it: runs, user tasks, triggers, dashboards, diagnostics, sign-in. |
| `library` | Library | What workflows are made from: activity definitions, templates, connections, secrets. |
| `settings`, `authoring`, `runtime`, `admin` | Settings | Settings, under the headings Studio, Workflow authoring, Runtime and Administration. Only `admin` also requires host-control read. |

Use `parentId` to join an existing page. Pages nest one level deep. A child inherits its parent's placement; with a
placement of its own it is listed in that area instead. Settings is flat: a child is a page of its own there.

| `childDisplay` | Children | The parent |
|---|---|---|
| not set | Listed below it. | Keeps its own page. |
| `"links"` | Listed below it. | A group: opens its first accessible child, and is left out when it has none. |
| `"views"` | Shown by the page itself as links. | The same group. |

With `viewLabel` a `"links"` or `"views"` parent keeps its own page too, and `"views"` lists it under that label,
such as Overview in Diagnostics. Feature-area navigation forwards the same fields.

`requiresFeature` needs every listed feature. `requiresRole` and `requiresPermission` need one of the listed values,
so list every permission that gives the page a use, such as read and manage.

Declare an `icon` for every page in a list. It sits in front of the page's name and on its workspace tab.
A page under Diagnostics also needs a `description`: one sentence that the Diagnostics overview shows with its link.

An area without accessible pages isn't shown, and an area with one page opens that page directly. On a screen of up
to 1024px, or when the user hides the page list, an area opens its pages over the content. On a phone the areas are
the one fixed bar, at the bottom. Search in the top bar (Ctrl+K or ⌘K) finds every accessible page and view by name.
Navigation helps people find a page; it does not protect it. Routes keep their own gates.

Use the shared page spacing tokens. The page gap is 24px; collection row density and domain workbench canvases retain their existing layout contracts. Do not introduce competing palette literals or module-local chrome scales.

## Expression preservation contributions

`StudioExpressionEditorContribution.variableAdditionPreservation` proves only the existing variable-addition operation. Promotion into a reusable graph asks the language owner separately through optional `reusableBoundaryPreservation` (`language`, `revision`, `allows`). Its verdict must prove that the unchanged source observes only explicit parameters and survives a closed value boundary. Workflows rewrites owned parameter identities, never language source. Missing, duplicate, faulting or unproved contributions refuse promotion; the revision and contribution identities participate in preview freshness.

The JavaScript module currently admits the same finite direct `args.<declared parameter>`/numeric-operand grammar used by its existing preservation implementation. The separate contribution names the stronger closed-dependency guarantee explicitly. It does not authorize arbitrary scripts or replace ordinary backend validation/publication. T006 composes this contribution in both resource editors.

## Standalone trigger configuration editors

The Workflows module provides the [standalone trigger collection and association surfaces](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/1217-standalone-triggers/ux-acceptance.md).
They discover routes and supported types through the selected backend's `elsa.api.standalone-triggers` capability.
The backend continues to own permissions, protected configuration, revisions, invocation grants and delivery authority.

A module can contribute a `StudioTriggerConfigurationEditorContribution` through the optional
`api.triggerConfigurationEditors` registry (`workflow.trigger.configuration-editors`). Match the backend's
`typeKey`, `schemaVersion` and, when supplied, `configurationEditorId`. The component receives JSON configuration,
validation findings and a disabled state; `onChange` returns the complete configuration, including preserved fields.
It supplies configuration authoring only. The normal backend preview/apply flow still controls changes.

Without one matching editor, or if an editor throws, Studio uses the backend's generic configuration fields and
preserves saved values. The registry is optional so modules also work with older hosts. Use the public SDK and
shared UI components; see the existing [configuration form](../../modules/Workflows/studio/Elsa.Studio.Workflows/Client/src/triggers/ConfigurationForm.tsx).
