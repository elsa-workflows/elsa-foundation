# Editing an Activity Definition

Opening a designed Activity Definition from the Library or its definition URL opens its editor. The existing Workflow Definition editor and the [shared module controls](../module-ui.md) are the interaction references.

The everyday surface shows the activity, its save/publication status, its authoring views and Test Run/Publish actions. History reveals drafts, versions and usage. Advanced reveals technical identity and provider details. Opening an activity does not create a draft or publish changes.

## Acceptance

- Resume the only active editable draft when the first page of drafts lists them all. Multiple active drafts, or drafts that continue on a further page, require a deliberate selection with readable labels.
- When no active draft exists, show the current published activity in the editor. Create a draft only after an authorized edit, and retain that first edit through autosave and reload.
- Keep technical details and lifecycle management collapsed by default; preserve direct draft, version and upgrade links and provide a route back from management to the editor.
- Explain read-only and unavailable states without choosing a different draft or overwriting server content. Retain save failures, conflicts, recovery and navigation protection.
- Verify collection return, browser Back/Forward, keyboard disclosure controls, the graph and contract views, and light/dark layouts at desktop and phone widths.
- Preserve a first edit when its clone request completes in a hidden workspace tab. Reopening a previously cloned draft after visiting another draft must load its current saved revision.

A source-owned activity whose recommended version is active opens in the editor in read-only mode; a CLR activity shows its Overview. When Studio cannot show the implementation, because the provider payload was not disclosed or Studio has no editor for the exact provider and schema, the editor says so and leaves the server data untouched.

## Where the tests live

- Unit tests: the `activityDefinition*.test.ts(x)` suites in `extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-definitions/__tests__/`.
- Browser fixtures: `studio/tests/browser/activity-definitions.spec.ts` and `studio/tests/browser/activity-definition-graph-authoring.spec.ts`.

These are supporting evidence. Composed-host acceptance follows [Studio UX acceptance](../../../docs/contributing/studio-ux-acceptance.md), and its evidence belongs on the pull request that changes the experience.
