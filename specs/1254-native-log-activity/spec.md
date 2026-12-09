# Feature Specification: Native Log activity, and Elsa 3 `Elsa.Log` converts to it

**Feature Branch**: `claude/3052-native-log-activity-000d00`

**Created**: 2026-12-07

**Status**: Implemented — PR #6636, 2026-12-07; approved by the coordinator the same day, decisions 1 and 2 as recommended. Decision 3 changed when every host moved to the kernel: a kernel host runs Log

**Initiative**: part of #3052 (Elsa 3 to Elsa 4 conversion).

**Input**: owner decision of 2026-12-07: a built-in Elsa 3 activity has a native Elsa 4 counterpart, so a definition
that uses it converts without host code. `Elsa.Log` is the first one found without a counterpart.

## Problem

An Elsa 3 workflow can hold a Log step:

```json
{
  "type": "Elsa.Log",
  "message": { "typeName": "String", "expression": { "type": "Literal", "value": "Acme order {OrderId} received" } },
  "arguments": { "typeName": "Object", "expression": { "type": "JavaScript", "value": "return { OrderId: getAcmeOrder().id };" } },
  "level": { "typeName": "LogLevel", "expression": { "type": "Literal", "value": "Information" } },
  "category": { "typeName": "String", "expression": { "type": "Literal", "value": "Acme.Orders" } }
}
```

Elsa 4 has no log activity. The converter refuses the definition with `ELS3-ACTIVITY-UNMAPPED-TYPE`, and the only route
today is for each host to write and register its own activity. One such step blocks a whole definition.

## What Elsa 3 does

Source: `elsa-workflows/elsa-extensions`, branch `release/3.6.4` (head `f519f397`), module `Elsa.Logging`
(`src/modules/diagnostics/Elsa.Logging/Activities/Log.cs`, with `Elsa.Logging.Core`). The activity is not in
`elsa-core`. Its type name is `Elsa.Log` (`[Activity("Elsa", "Diagnostics", …)]` on class `Log`).

| Input | Type | Default | What it does |
|---|---|---|---|
| `Message` | String | `""` | The message, a Microsoft.Extensions.Logging template (`{OrderId}`). A null input faults the step (`Message is required.`). |
| `Arguments` | Object | none | Values for the placeholders. A string that parses as a JSON object is parsed first. An array an expression returns gives its items. An object or dictionary gives one name/value pair per member, **by position**: `{OrderId}` with `{ OrderId: 42 }` is written as `[OrderId, 42]`, not `42`. Any other string is one positional value, and that includes a list written as literal text (`[42,"acme"]`). A number or a Boolean a script returns gives no values, so the message is written as it is. |
| `Attributes` | Dictionary of String to Object | none | Written as a logging scope around the entry. The activity always adds `WorkflowDefinitionId`, `WorkflowDefinitionVersionId`, `WorkflowDefinitionVersion` and `WorkflowInstanceId`, replacing an author's key of the same name. |
| `Level` | `LogLevel` | `Information` | Trace, Debug, Information, Warning, Error, Critical. A null input runs as Trace (the type's first value). |
| `Category` | String | `Process` | The logger category. Blank means `Process`. |
| `SinkNames` | Collection of String | none | The names of the sinks to write to. Empty means the host's configured default sinks. |

Outcome: `Done` only (a `CodeActivity`).

Where it writes. The step puts the entry on an in-memory queue and completes. A background worker of the host takes
it and writes it to each named sink. A sink is a private logger factory of its own (console or a Serilog file, built
from the `LoggingFramework` configuration section, or added in code), with its own minimum level and category filters.
It is not the host's own logging.

| Case | Elsa 3 |
|---|---|
| Does the step wait for the write? | No. It completes when the entry is queued. |
| A sink fails | The worker catches it and reports an error on the host's own log. The step and the workflow are not affected. Other entries continue. |
| A name in `SinkNames` that no sink has | Skipped without any report. |
| No sinks named and no defaults configured | Nothing is written, without any report. |
| The host stops with entries queued | They are lost. The queue is in memory and unbounded. |
| The level is disabled for a sink | Not written to that sink. |

## Decisions (1 and 2 agreed 2026-12-07, as recommended; 3 changed when every host moved to the kernel)

| # | Question | Recommendation |
|---|---|---|
| 1 | Named sinks. Elsa 4 has no sink catalogue. | **Refuse with guidance** when `SinkNames` holds a value. Elsa 4 writes to the host's logging and the operator routes by category there. Honouring names would need a sink registry, console and file sink factories and their configuration: a logging framework of its own beside the host's. No fallback: a definition that names sinks does not convert until the names are cleared. |
| 2 | Elsa 3's four automatic attributes. An Elsa 4 step knows its workflow execution id, not the definition id, version id or version. | **Reported difference.** Elsa 4 adds `WorkflowInstanceId` (the execution id). The other three are not added. Giving every step the definition's identity is a runtime change outside this spec. |
| 3 | The kernel (`Kernel.Native`), which every host runs on. It has no logging contract. | **Run it as an installed activity.** Log needs nothing from the kernel: no wait, no structure, no credential and no connection. The kernel catalog does not list Log, so the mapping onto the kernel places it as a hosted node and the host runs this one activity, which writes to the host's logging. No second Log is written for the kernel, and the kernel gets no logging contract. |

## User Scenarios & Testing *(mandatory)*

Actors: **workflow authors** (place a Log step), **operators** (configure the host's logging), **migration engineers**
(convert Elsa 3 definitions).

### User Story 1 - A workflow writes a log entry (Priority: P1)

An author places a Log step with a message, a level and a category. When the step runs, the host's logging receives
one entry with that level, category and message, and the step completes with `Done`.

**Why this priority**: this is the missing activity.

**Independent Test**: run a Log step against a host with a capturing logger provider and read the captured entry.

**Acceptance Scenarios**:

1. **Given** message `Acme order received`, no other input, **When** the step runs, **Then** one entry is written at
   Information in category `Process`, and the step completes with `Done`.
2. **Given** level `Warning` and category `Acme.Orders`, **When** the step runs, **Then** the entry has that level and
   category.
3. **Given** message `Acme order {OrderId} from {Customer}` and arguments `{ "Customer": "acme", "OrderId": 42 }`,
   **When** the step runs, **Then** the entry reads `Acme order 42 from acme`, and a structured provider receives
   `OrderId = 42` and `Customer = "acme"`.
4. **Given** the same message and arguments `[42, "acme"]`, **When** the step runs, **Then** the entry reads the same.
5. **Given** attributes `{ "AcmeTenant": "north" }`, **When** the step runs, **Then** the entry is written inside a
   logging scope that holds `AcmeTenant = "north"` and `WorkflowInstanceId`.
6. **Given** a host whose logging has category `Acme.Orders` set to Warning, **When** a step logs at Information in
   that category, **Then** nothing is written and the step completes with `Done`.

### User Story 2 - A failing log destination does not fail the workflow (Priority: P1)

**Why this priority**: in Elsa 3 a Log step could never fail a workflow. A converted workflow must not start failing
because a log file is locked.

**Independent Test**: run a Log step against a logger provider that throws.

**Acceptance Scenarios**:

1. **Given** a logger provider that throws on write, **When** the step runs, **Then** the step completes with `Done`
   and the failure is reported once, at Error, on the activity's own diagnostic category
   (`Elsa.Activities.Primitives.Activities.Log`), without the entry's message, arguments or attributes.
2. **Given** that the report itself fails too, **When** the step runs, **Then** the step still completes with `Done`.

### User Story 3 - An Elsa 3 definition with a Log step converts (Priority: P1)

**Why this priority**: this is the migration blocker.

**Independent Test**: convert the `acme` fixture and publish the result on a host with no host-written activity.

**Acceptance Scenarios**:

1. **Given** an `Elsa.Log` step with no inputs at all, **When** it is converted, **Then** it becomes a Log step with
   message `""`, level Information and category `Process`, and the definition publishes.
2. **Given** an `Elsa.Log` step with message, level and category as literals or expressions, **When** it is converted,
   **Then** each input is carried over, an expression as the same expression, and no finding names those inputs.
3. **Given** any converted `Elsa.Log` step, **Then** the report carries the warning `ELS3-BEHAVIOUR-LOG-DESTINATION`
   once for that step (see FR-016).
4. **Given** an `Elsa.Log` step with `Arguments` set, **When** it is converted, **Then** it converts and the report
   carries the warning `ELS3-BEHAVIOUR-LOG-ARGUMENTS-BY-NAME` for that step (see FR-017).
5. **Given** an `Elsa.Log` step whose `SinkNames` holds a value (a literal list with at least one name, or any
   expression), **When** it is converted, **Then** the definition is refused with
   `ELS3-ACTIVITY-REMOVED-INPUT-BOUND` at that step, and the guidance says what to do (see FR-018).
6. **Given** an `Elsa.Log` step whose `SinkNames` is absent, null or an empty list, **When** it is converted, **Then**
   it converts.

### Edge Cases

- No arguments, or an empty object or list: the message is written as it is, braces included, as in Elsa 3. A message
  that holds JSON text (`Acme payload {"id":42}`) is therefore safe without arguments.
- A placeholder with no value (`{Customer}` and arguments `{ "OrderId": 42 }`): the entry is written, with `(null)` in
  that place. The step does not fail.
- More array items than placeholders: the extra items are ignored.
- Arguments with a template the logger rejects (`Acme payload {"id":{OrderId}}`, a lone `}` after a placeholder): the
  entry is not written, the failure is reported as in FR-008, and the step completes. Elsa 3 lost the entry the same
  way, in its worker.
- A message without a placeholder is written as it is, also with arguments: `{{` stays `{{`. With a placeholder the
  message is a template, and `{{` is written as `{`. This is the logger's own behaviour, so Elsa 3 did the same.
- Arguments given as a string holding a JSON object (`"{\"OrderId\":42}"`, as a Liquid template produces): parsed and
  used by name, as Elsa 3 parsed it. Any other string is one positional value.
- An argument or attribute value that is an object or a list is written as its compact JSON text.
- Level `None`: nothing is written, as in Elsa 3.
- A blank category: `Process`. A category is used as given, not trimmed.
- A null message: an empty message is written. Elsa 3 faulted the step when a message expression gave null; the
  converter cannot see that, so it is listed under the remaining differences.
- A secret bound to message, arguments, attributes or category: refused at publish, as for Write Line (the value
  would be echoed to output).
- Elsa 3 `runAsynchronously: true` on the step: already refused for every activity; unchanged.

## Requirements *(mandatory)*

### Functional Requirements

**The activity**

- **FR-001**: Elsa 4 MUST have a built-in activity `Log` in the package `Elsa.Activities.Primitives`, next to Write
  Line and Fault, with catalog type key `Elsa.Activities.Primitives.Activities.Log`. It is available wherever the
  `ActivitiesPrimitives` feature is on. No new package, feature or module.
- **FR-002**: Inputs, all optional:

  | Key | Type | Default |
  |---|---|---|
  | `message` | String | `""` |
  | `level` | `Microsoft.Extensions.Logging.LogLevel`, offered as Trace, Debug, Information, Warning, Error, Critical | `Information` |
  | `category` | String | `Process` |
  | `arguments` | JSON value | none |
  | `attributes` | Dictionary of String to JSON value | none |

  There is no sinks input.
- **FR-003**: The one outcome is `Done`.
- **FR-004**: The step MUST write one entry through the host's `ILoggerFactory`, with the logger category from
  `category` (blank means `Process`), the level from `level`, and `message` as the message template.
- **FR-005**: Arguments fill the template's placeholders. An array fills them by position. An object fills them by
  placeholder name: an exact, case-sensitive match on the name as the logger reads it, which is without surrounding
  spaces, without a leading `@` or `$` (a structured provider's capture hint), and without alignment or format. A string that parses as a JSON object is used as that object. Any other single
  value is the first positional value. A placeholder without a value gets null. Extra values are ignored. With no
  arguments, or an empty object or array, the message is not treated as a template: it is written as it is.
- **FR-006**: A value that is a JSON string, number, Boolean or null is passed as the matching .NET value. An object
  or array is passed as its compact JSON text, with characters outside ASCII written as they are. The same holds for attribute values.
- **FR-007**: The entry MUST be written inside a logging scope that holds the attributes and `WorkflowInstanceId`
  (the workflow execution id). `WorkflowInstanceId` replaces an author's key of the same name.
- **FR-008**: The step MUST NOT fail because writing fails. A failure is reported at Error on the category
  `Elsa.Activities.Primitives.Activities.Log`, naming the exception type only. If that report fails, it is dropped.
- **FR-009**: The step writes in its own execution and completes after the logger call returns. Whether a provider
  buffers is the provider's concern.
- **FR-010**: The activity MUST refuse a secret binding on `message`, `arguments`, `attributes` and `category`
  (reason: echoed to output).
- **FR-011**: The activity is NOT marked background-safe and keeps the default side-effect profile (External). An
  author cannot place it in the background. Nothing has to be declared to be safe. Consequence, stated: when the
  runtime re-runs an attempt after a crash, the entry can be written again.
- **FR-012**: A kernel host runs Log as an installed activity (decision 3). The kernel catalog
  (`NativeActivityCatalog`) neither maps Log to an activity of its own nor lists it as unsupported, so a kernel host
  shows it in the toolbox and publishes a definition that holds it. On a host that persists every step, the step's
  attempt is committed before it runs, as for every installed activity that is not declared safe to replay.

**The conversion**

- **FR-013**: The Elsa 3 activity map MUST map `Elsa.Log` to the Log activity. No host code, no wrapper workflow.
- **FR-014**: Per Elsa 3 input:

  | Elsa 3 input | Result | Detail |
  |---|---|---|
  | `Message` | converts as is | Absent: `""`. A null input is refused: Elsa 3 faults the step on it. |
  | `Level` | converts as is | Absent: `Information`. Null: `Trace`, which is what Elsa 3 ran with. A literal is the level's name or number. |
  | `Category` | converts as is | Absent or blank: `Process`. |
  | `Arguments` | converts with a reported difference | FR-017. A literal must be JSON; an expression must be declared Object (the existing JSON contract, `ELS3-ACTIVITY-VALUE-OUTSIDE-CONTRACT` otherwise). |
  | `Attributes` | converts as is | The automatic attributes differ: FR-016. |
  | `SinkNames` | refused with guidance when it holds a value | FR-018. Absent, null or `[]` converts. |

- **FR-015**: The outcome `Done` converts as is.
- **FR-016**: Every converted `Elsa.Log` step carries the warning `ELS3-BEHAVIOUR-LOG-DESTINATION`. Its text states:
  - Elsa 3 queued the entry and a background worker wrote it to the host's default sinks (`LoggingFramework`
    configuration), each with its own minimum level and category filters. Elsa 4 writes it to the host's own logging
    under the step's category, during the step.
  - What to do: in the Elsa 4 host's logging configuration, send the category (for example `Process` or
    `Acme.Orders`) to the destinations the Elsa 3 default sinks wrote to, with the same minimum level.
  - Elsa 3 added `WorkflowDefinitionId`, `WorkflowDefinitionVersionId` and `WorkflowDefinitionVersion` to every
    entry. Elsa 4 adds only `WorkflowInstanceId`. What to check: log queries and dashboards that filter on the three.
    What to do when one is needed: add it to the step's Attributes in Elsa 3 as a literal (for example
    `WorkflowDefinitionId` = the definition's id) and run the migration again. Elsa 3 writes its own value over it, so
    nothing changes there; Elsa 4 writes the literal.
  - Entries queued in Elsa 3 were lost when the host stopped. In Elsa 4 an entry can be written twice when a step is
    retried after a crash.
- **FR-017**: A step with `Arguments` set carries the warning `ELS3-BEHAVIOUR-LOG-ARGUMENTS-BY-NAME`: Elsa 3 filled
  placeholders by position, and for an object each value was the pair, so `Acme order {OrderId}` with
  `{ OrderId: 42 }` read `Acme order [OrderId, 42]`. Elsa 4 fills an object's values by placeholder name: `Acme order
  42`. Before/after example, and what to check: log searches and alerts that match the old text. The text also names
  the two other cases that differ: a single number or Boolean a script returns filled nothing in Elsa 3 and fills the first placeholder
  in Elsa 4, and a list written as literal text was one value in Elsa 3 and fills by position in Elsa 4. A list an
  expression returns fills by position in both.
- **FR-018**: A step whose `SinkNames` holds a value is refused with `ELS3-ACTIVITY-REMOVED-INPUT-BOUND`. The text
  states: Elsa 3 wrote the entry only to the named sinks; Elsa 4 has no named sinks and writes to the host's logging,
  where the destination is chosen by category. Change in Elsa 3: clear Sinks on the step, and when the entry must
  reach a destination of its own, give the step its own category. Before: Sinks `AcmeAuditFile`, Category `Process`.
  After: Sinks empty, Category `Acme.Audit`. Then route `Acme.Audit` in the Elsa 4 host's logging configuration.
  Check: the entry arrives where the named sink wrote. The finding does not quote the sink names.
- **FR-019**: The two new codes are in the migration code table, the diagnostic-code contract, the member map
  (spec 236) and the Mapping README.

### Key Entities

- **Log activity**: the built-in step of FR-001 to FR-012.
- **Log entry**: level, category, message template, values, and a scope of attributes.

## Remaining differences after this spec

1. Named sinks: not supported; refused with guidance.
2. Destination: the host's logging by category, not the `LoggingFramework` sinks. The operator configures it.
3. Automatic attributes: `WorkflowInstanceId` only.
4. Object arguments are matched by name; Elsa 3 wrote name/value pairs by position. A single number or Boolean a script returns, and
   a list written as literal text, fill placeholders in Elsa 4 and did not in Elsa 3.
5. The write happens in the step, not on a queue. An entry is not lost at shutdown; it can be written twice on a
   retry.
6. A sink failure in Elsa 3 was reported by the worker; in Elsa 4 by the activity. Neither fails the step.
7. A message expression that gives null at run time faulted the Elsa 3 step (`Message is required.`); the Elsa 4 step
   writes an empty message. A message input that is null in the definition is refused at conversion.

## Out of scope

- A sink catalogue, sink factories or a `LoggingFramework` configuration section in Elsa 4.
- Definition identity on the activity execution context.
- A Log activity of the kernel's own (`Kernel.Native`), and a kernel logging contract. A kernel host runs the one
  activity of this spec (decision 3).
- Studio screens: the catalog is reconciled from the package, and Studio shows built-ins from the catalog. The one
  change is that Log joins the activities a block may hold when it is promoted to a reusable activity, as Write Line
  does.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: The `acme` fixture with `Elsa.Log` steps converts and publishes on the import test host, which has no
  host-written activity, with no `ELS3-ACTIVITY-UNMAPPED-TYPE`.
- **SC-002**: Running the converted fixture writes the expected entries (level, category, text, scope) to a capturing
  logger.
- **SC-003**: Every row of FR-014 has a conversion test; every acceptance scenario of stories 1 and 2 has a unit test.
- **SC-004**: `Elsa3MigrationCodeTableTests` and `Elsa3ActivityMapCoverageTests` pass with the new entry and codes.

## Assumptions

- The Elsa 3 facts come from reading the 3.6.4 source, not from running it. The rendering of a name/value pair as
  `[OrderId, 42]` follows from `KeyValuePair`'s text form through the Microsoft.Extensions.Logging formatter.
- A host that runs converted workflows has logging configured; the conversion cannot check that.
