# Native Task Form Designer

The reusable task form editor is a visual form-definition tool, not a workflow response form. The designer previews fields with the same task form renderer that `BasicTaskForm` uses, so authors see the controls recipients will get.

## Acceptance

- Authors can add text, long text, number, yes/no, date, and choice fields, plus any field controls a module contributes, from a discoverable palette. The palette reports the number of fields in the form and the 100-field maximum, explicitly indicating when the limit is reached.
- The canvas supports selection, pointer and keyboard drag sorting, explicit move controls, duplication, and removal. Stable editor row identities are separate from persisted response keys.
- The properties panel edits labels, response keys, field type, required/read-only state, help text, and field-specific validation. Applicable advanced controls are collapsed initially and titled Validation or Choices; field types without such controls have no empty disclosure.
- Empty or duplicate keys, missing labels, invalid choice lists, reversed numeric bounds, invalid character limits, and more than 100 fields are explained and prevent publication.
- Recipient preview uses the task form renderer shared with `BasicTaskForm`. Preview responses are temporary and never enter the immutable form publication payload.
- The layout uses the documented `--studio-*` token contract, has accessible names for field actions, and at narrow widths collapses the palette and properties into side rails that expand one at a time, without horizontal overflow.
- Existing form permissions, immutable version creation, task pinning, server-side validation, and version-conflict recovery remain authoritative and unchanged.

## Where the tests live

- Component tests: `formDesigner.test.tsx` and `formDesignerNullable.test.tsx` in `extensions/UserTasks/studio/Elsa.Studio.UserTasks/Client/src/__tests__/`.
- Browser fixtures: `studio/tests/browser/user-task-form-designer.spec.ts`, `user-task-form-designer-actions.spec.ts` and `user-task-form-designer-properties.spec.ts`.

The browser fixtures render the designer in an isolated Vite page, not a composed Elsa host. Composed-host acceptance follows [Studio UX acceptance](../../../docs/contributing/studio-ux-acceptance.md), and its evidence belongs on the pull request that changes the experience.
