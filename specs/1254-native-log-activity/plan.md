# Implementation Plan: Native Log activity (spec 1254)

**Spec**: [spec.md](spec.md) · **Branch**: `claude/3052-native-log-activity-000d00` · **Base**: `initiative/3052-elsa3-to-elsa4-conversion`

## Summary

One new activity class in `Elsa.Activities.Primitives`, one entry in the Elsa 3 built-in activity map, two behaviour
warning codes, and the kernel's left-out list grows by one. No new project, feature, extension point or pattern.

## Constitution check

- Placement follows Write Line and Fault (same package, found by the assembly scan; no registration list). No new
  module (§2.24.2: nothing new introduced).
- The activity takes `ILoggerFactory` by constructor injection, as `Delay` takes its scheduler.
- Catalog (§E2.8): a new type key at its first version; no existing hash changes.
- Extension-point catalog: no seam added, so no entry.
- Tests: xunit only.

## Design

### Activity (`essentials/src/Activities/Primitives/Elsa.Activities.Primitives/Activities/Log.cs`)

- Inputs `message`, `level`, `category`, `arguments` (`JsonElement?`), `attributes`
  (`IReadOnlyDictionary<string, JsonElement>?`). Outcome `Done`. Not background-safe, default side-effect profile.
- `LogTemplate` (internal, same folder): reads the placeholder names of a Microsoft.Extensions.Logging template
  (`{{` is an escaped brace; a name ends at `,` or `:`; a leading `@` or `$` is not part of the name) and builds the
  value array of FR-005 and FR-006.
- Execution: logger from the factory by category; return when the level is off; scope = attributes plus
  `WorkflowInstanceId`; `logger.Log(level, message, values)`. Any exception is caught and reported per FR-008.

### Kernel

`NativeActivityCatalog.Unsupported` gains the Log key; the counts in the kernel checks and the Workbench shell test
move from 8/34 to 9/35.

### Conversion (`extensions/Elsa3/src/Mapping`)

- Map entry `Log`: `DefaultFlip` for Message (`""`), Level (`Information`), Category (`Process`, blank emits
  `Process`); `Narrow(JsonOnly)` for Arguments with the by-name warning; `Carry` for Attributes; `Removed` for
  SinkNames; entry-level warning `ELS3-BEHAVIOUR-LOG-DESTINATION`.
- A narrowed input raises its rule's behaviour warning when bound (today only Carry and DefaultFlip do).
- `RemovedInputLoss` gets the SinkNames text of FR-018.
- Codes in `Elsa3ActivityDiagnosticCodes`, messages and guidance in the normalizer's dictionaries, entries in
  `Elsa3MigrationCodeTable`.

### Tests

| Where | What |
|---|---|
| `Elsa.Activities.Runtime.Tests` | `LogActivityTests`: stories 1 and 2, the edge cases, against a real `LoggerFactory` with a capturing provider. |
| Behavioral tests | a Log drive; side-effect and background sets unchanged (Log is in neither). |
| Activity contract snapshot | regenerated. |
| Kernel checks, Workbench shell test | counts. |
| `Elsa3.Mapping.Tests` | surface fixture gets `Elsa.Log`; conversion tests per FR-014 row, including the finish-line shape (null sinks, null arguments, script message and attributes). |
| Elsa 3 import integration tests | an `acme` fixture converts, publishes and runs, and the entries are captured (SC-001, SC-002). |
| `Elsa3.Migration.Tests` | code table; golden report only if it changes. |

### Docs

Primitives README, `specs/236-elsa3-activity-map/member-map.md` and `contracts/diagnostic-codes.md`, Mapping README,
`docs/reference/elsa3-migration-readiness.md` where it lists codes.
