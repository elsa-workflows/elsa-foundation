# Contextual refresh

## Acceptance

- **Goal:** Refresh the active collection without losing filters, pagination, selection or work in progress. Optionally keep an operational list current at a chosen interval.
- **Reference:** Workflow Definitions and the shared `StudioPageHeader` action area; [module UI guidance](../module-ui.md).
- **States:** No Contribution (no control), manual default, immediate refresh, loading/disabled, automatic interval selected, hidden browser tab, inactive workspace tab, open mutation dialog, empty/populated lists, request failure/retry, access denied, backend/view change, narrow layout, light/dark modes.
- **Coverage:** Shared-control timer and keyboard tests; workflow collection integration tests for retained state and pending refresh; browser checks for rendered placement, selectable intervals, focus return and narrow layouts.
- **Excluded:** Editors, inspectors and unrelated collections do not opt in. Existing Run observation and Dashboard refresh orchestration are separate capabilities and are unchanged.

## Ownership

The shared page header owns the contextual refresh Slot, `studio.page-header.refresh`.
Views opt in through a `StudioRefreshContribution` on `StudioPageHeader.refresh`.
The header owns placement and the shared control owns scheduling; the view owns data,
authorization, request state and local state. No global reload or cross-view refresh is performed.

Manual is the default, and auto-refresh is offered only where the view opts in. The intervals, pausing rules
and the rest of the module-author contract are in [module UI guidance](../module-ui.md#contextual-refresh).

## Where the tests live

- Shared control: `studio/src/essentials/Elsa.Studio.Hosting/Client/src/__tests__/refreshControl.test.tsx`, plus the no-Contribution check in `a11y.test.tsx` beside it.
- Workflow Definitions opt-in: `studio/src/essentials/Elsa.Studio.Workflows/Client/src/__tests__/workflowDefinitions.test.tsx`.
- Browser fixture: `studio/tests/browser/contextual-refresh.spec.ts`.

These are supporting evidence. Composed-host acceptance follows [Studio UX acceptance](../../../docs/contributing/studio-ux-acceptance.md), and its evidence belongs on the pull request that changes the experience.
