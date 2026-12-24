# Feature Specification: Elsa 3 Execute Workflow converts to an awaited Dispatch Workflow with the child's output

**Feature Branch**: `agent/claude/3052-spec1245-execute-workflow`

**Created**: 2026-11-26

**Status**: Implemented

**Input**: Issue #5838 (part of initiative #3052, a row of #1152). On 2026-11-26 the coordinator chose an awaited
Dispatch Workflow that returns the child's output, rather than inlining the child as a reusable graph activity. Elsa 3's
Execute Workflow ran a separate child instance and waited for its output, so the dispatch keeps that identity and
lifecycle.

## Problem

An Elsa 3 workflow `acme.order-intake` checks credit, then an address, through two published child workflows.

1. **Execute Workflow** runs `acme.credit-check`, which declares the output `Decision`. It captures `Result` into the
   variable `Credit`, and a script reads `getCredit().Output.Decision`.
2. **Dispatch Workflow** with `WaitForCompletion` true runs `acme.address-check`, which declares the output
   `Normalized`. It captures `Result` into `Address`, and a script reads `getAddress().Normalized`.

Elsa 3 hands each child's output back to the caller. What `Result` holds depends on the activity:

| Elsa 3 activity | What `Result` holds |
|---|---|
| Execute Workflow | An `ExecuteWorkflowResult`: `WorkflowInstanceId`, `Status`, `SubStatus`, and `Output`, the child's output dictionary. If the child suspended and the parent waited, it holds the bare output dictionary instead. |
| Dispatch Workflow, awaited | The child's output dictionary (output name → value). |
| Dispatch Workflow, not awaited | Never set. |

In Elsa 3, a child that faults still counts as finished, so the parent continues on `Done` with whatever output the
child wrote. A child that is cancelled never resumes an awaited parent, which stays suspended: cancellation raises
`WorkflowCancelled`, not `WorkflowExecuted`.

The converter maps both activities to an Elsa 4 Dispatch Workflow that waits, but it carries no `Result` over. Both
captures are refused with `ELS3-ACTIVITY-OUTPUT-NOT-REPRESENTABLE`, so `acme.order-intake` cannot be imported. The
reason is that Elsa 4's `Result` has another shape: `childWorkflowExecutionId`, `status`, an `outputs` list of
`{name, value, declaredType, isRedacted}` entries, and `diagnosticMetadata`. A converted script would read `undefined`.

The S-15 JTest corpus (branch `agent/claude/3052-s15-jtest-impl`, ledger `extensions/Elsa3/tests/JTest/ledger/`) shows
the same gap:

- `composition-execute-workflow-root.json` is refused. Its suite `composition/execute-workflow-tests.json` asserts
  `body.Output.CustomOutput.property1`, which the root reads from the captured Execute Workflow result.
- `composition-dispatch-root-workflow.json` converts only as an adjusted copy without the `result` capture. Its suites
  `dispatch-workflow-awaitCompletion` and `dispatch-workflow-handling-input-output` assert the awaited output
  (`activityState.Value.CustomOutput…`), so they fail.

## Rule and boundary

The specification has two parts:

- **Elsa 4 runtime.** Dispatch Workflow gets one data output, `Output`: the completed child's named outputs as one
  JSON object, holding the child's committed values unchanged. It also gets a `Status` output: the status the
  outcome names, as data a later step can read. The `Result` output is removed. Its status repeats the
  outcome, and its `outputs` were a diagnostics view of the same values, so an author would see two outputs holding
  nearly the same thing. The terminal status and the safe diagnostics stay in the activity's stored result. They are
  not a named output, but the whole-result read (`$result`) still reaches them, as it reaches `Result` today.
- **Converter.** The Elsa 3 converter carries an awaited Dispatch Workflow's `Result` to `Output`. It converts an
  Execute Workflow `Result` capture and every read of it: each read becomes the Elsa 4 value it stood for. It routes
  `Done` the way Elsa 3 did.

### Build on #4229, not beside it

main's clean-slate execution-kernel program (#4229) already models this. Its Native Dispatch Workflow completes with
`DispatchResult(Output, Status)`, where `Output` is the child's `output` object of named workflow outputs. Its mapping
from the current activity (`NativeActivityShapes`) refuses a `Result` read because the two shapes differ. The refusal
says to remove the read "until the shapes match".

This specification gives the current activity the kernel's shape: an `Output` that is the child's named outputs, and
no structured `Result`. The kernel's `Result` refusal then has nothing left to refuse. Nothing about kernel dispatch is
duplicated here. Four pieces belong to #4229,
and the coordinator raises them there (see [Raised with #4229](#raised-with-4229)).

The default runtime is still the current core. On main, the Workbench refuses Dispatch Workflow at publish only when the
opt-in Core Preview publications are on (`KernelHostCapabilities.Children` false, K10). So nothing here waits on #4229 to
pass on the default Workbench.

### Data, not diagnostics

`Output` cannot be built from the entries that today's `Result.outputs` holds. Those come from `IWorkflowOutputSource`,
which applies the runtime diagnostics capture policy. Its default level for workflow outputs is a diagnostic snapshot, so by default each
value arrives in one of two forms:

- a preview envelope, with strings over 256 characters truncated and objects cut at 32 properties;
- redacted, when the output's name looks sensitive (for example `token`), including the names of nested properties.

That suits an inspection view, but it is not data. `Output` therefore holds the child's committed output values
themselves, unaffected by any diagnostics setting. The diagnostics-view entries are removed with `Result`. The child's
outputs stay inspectable on the child's own execution.

A child's Set Output keeps the value protection policy of what it wrote. Two kinds of output are left out of `Output`:

- an output whose policy protects it: marked sensitive, required to be encrypted, or carrying a redaction mode or a
  retention policy;
- an output that is not stored inline: no inline payload, or a policy whose minimum storage is not inline.

Set Output refuses a withheld value, so an encryption-required output can only be an explicit null.

Carrying these raw would put them in the resume intent, the bookmark stimulus and the parent's variable, where the
child's policy no longer applies. [ADR 0045](../../docs/adr/0045-workflow-value-flow-uses-role-owned-bindings-and-immutable-invocation-records.md) §9
forbids that downgrade. The current projection pipeline gives an output one static policy, so it cannot carry a
per-value policy.

Leaving a value out keeps §9: nothing is downgraded. ADR 0046 V6 then requires a loss to be declared, never silent.
So the omission is visible in two ways:

- **At design time.** The `Output` contract description states it: a declared loss under
  [ADR 0046](../../docs/adr/0046-output-binding-coercion-uses-pinned-value-representations.md) V6.
- **In each run.** When the dispatch resumes, it reports one execution warning that names every output it left out.
  The names are the child's declared contract names, not value data, so the warning carries names and never a value.

Today's `Result.outputs` carries a preview of a redaction-mode or retention-governed value (#5851). Removing those
entries closes that gap on the initiative branch.

Elsa 3 had no such policies, so no converted workflow loses a value by this rule. A host that wants protected child
outputs to reach a parent needs per-value policy propagation through captures. That is new ADR 0045 §9 work, and it is
not built here: no one needs it yet.

No ADR or ADR amendment is needed. This changes an activity's outputs and converter rules. It applies
[ADR 0091](../../docs/adr/0091-json-data-passes-through-unchanged-and-every-serializer-derives-from-one-baseline.md):
JSON data passes through unchanged. It changes no rule in an ADR.

Out of scope:

- A dynamic child: a `WorkflowDefinitionId` set by an expression. It stays refused as it is today (spec 236), because
  Elsa 4 pins the exact child at publish.
- `BulkDispatchWorkflows`: spec 1242.
- Running the child inline as a reusable graph activity. That option was rejected.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - An awaited Dispatch Workflow returns the child's output (Priority: P1)

A workflow author authoring in Elsa 4 dispatches a child, waits for it, and reads the child's outputs by name without
unpacking a list.

**Why this priority**: The converter cannot carry the Elsa 3 result over until Elsa 4 has a place for it. It is also
the shape the kernel already uses.

**Independent Test**: Publish a child `acme.credit-check` that sets the output `Decision` to `"approved"`. Publish a
parent that dispatches it with `WaitForCompletion` true, captures `Output` into `Credit`, and returns
`variables.Credit.Decision`.

**Acceptance Scenarios**:

1. **Given** the parent above, **When** it runs and the child completes, **Then** `Credit` is
   `{ "Decision": "approved" }`, the script returns `"approved"`, and the dispatch selects `Completed`.
2. **Given** a child that declares two outputs and sets only one, **When** the parent captures `Output`, **Then** the
   object holds the output the child set and nothing for the other.
3. **Given** default diagnostics settings, and a child whose outputs are `Summary` (a 1,000-character string) and
   `token` (a string), **When** the parent captures `Output`, **Then** both values arrive unchanged.
4. **Given** a child output marked sensitive, or required to be encrypted, or carrying a redaction mode or a retention policy, or not stored inline, **When** the parent
   captures `Output`, **Then** that output is left out of the object, and the dispatch reports one execution warning
   naming it, without its value. There is one test per kind; for encryption the value is an explicit null.
5. **Given** a child that faults or is cancelled, or a start that fails, **When** the dispatch resumes, **Then**
   `Output` is `{}`. A later `variables.Credit.Decision` reads `undefined` rather than throwing, and no child data
   crosses (spec 100).
6. **Given** `WaitForCompletion` false, **When** the dispatch completes with `Dispatched`, **Then** `Output` is absent.

---

### User Story 2 - An awaited Elsa 3 Dispatch Workflow keeps its result (Priority: P1)

A migrating user imports an Elsa 3 workflow that captures an awaited Dispatch Workflow's `Result` and reads the child's
outputs by name.

**Why this priority**: The awaited result is the gap #1152 records. It blocks two S-15 suites.

**Independent Test**: Convert the `acme.address-check` node from the Problem section and run it. Separately, convert the
original `composition-dispatch-root-workflow.json` with only its `channelName` cleared. The S-15 session does this
part (FR-013).

**Acceptance Scenarios**:

1. **Given** an Elsa 3 Dispatch Workflow node that captures `Result`, **When** it is converted, **Then** the Elsa 4 node
   captures `Output` into the same variable, and conversion raises no `ELS3-ACTIVITY-OUTPUT-NOT-REPRESENTABLE`.
2. **Given** that conversion, **When** the workflow runs and the child completes, **Then** a script reading
   `getAddress().Normalized` (converted to read the variable) returns the child's `Normalized` output.
3. **Given** `WaitForCompletion` bound to an expression that evaluates to false, **When** the converted workflow runs,
   **Then** the dispatch selects `Dispatched`, and the captured variable keeps its value, as in Elsa 3.
4. **Given** the S-15 dispatch root with its `result` capture restored, **When** the
   `dispatch-workflow-awaitCompletion` and `dispatch-workflow-handling-input-output` suites run on Elsa 4, **Then** their
   output assertions pass. Their other blocker, #5818 (the child's busy-wait script), is separate.

---

### User Story 3 - Execute Workflow converts with Elsa 3's flow (Priority: P1)

A migrating user imports an Elsa 3 workflow that runs a child with Execute Workflow. The child runs as its own instance,
and the parent continues after it, as in Elsa 3.

**Why this priority**: Execute Workflow is the common Elsa 3 composition activity. Today a converted Execute Workflow
does not wait when `WaitForCompletion` is false or bound. It also stops its branch when the child faults.

**Independent Test**: Convert Execute Workflow nodes with `WaitForCompletion` unset, literal false, and bound to an
expression, each followed by a node on `Done`. Run each with a child that completes and with a child that faults.

**Acceptance Scenarios**:

1. **Given** any `WaitForCompletion` value, **When** an Execute Workflow node is converted, **Then** the Elsa 4 node has
   `WaitForCompletion` literal true, and the existing warning `ELS3-BEHAVIOUR-EXECUTE-WORKFLOW-DURABLE` is raised once.
2. **Given** `WaitForCompletion` unset, null, literal false or bound, **When** it is converted, **Then** the warning also
   says that Elsa 4 waits where Elsa 3 continued past a child that suspended. Elsa 3 ran an unset value as false. Only
   a literal true omits the sentence.
3. **Given** a child that completes or faults, **When** the converted parent runs, **Then** the node on Elsa 3's `Done`
   runs in both cases.
4. **Given** an Execute Workflow node that captures `Result` into `Credit`, and scripts that read
   `getCredit().Output.Decision`, `getCredit().SubStatus`, `getCredit().WorkflowInstanceId` and `toJson(getCredit())`,
   **When** it is converted and run with a child that completes, **Then** the reads return:
   - the child's `Decision`;
   - `"Finished"`;
   - the child's execution id;
   - an object with Elsa 3's keys holding those values.

   With a child that faults, `SubStatus` reads `"Faulted"` (FR-010).
5. **Given** a captured `Result` variable that another node also writes, **When** it is converted, **Then** it is refused
   with `ELS3-ACTIVITY-OUTPUT-NOT-REPRESENTABLE` and guidance that names the other writer.

---

### User Story 4 - Elsa 3's flow after an awaited dispatch (Priority: P2)

A migrating user whose awaited Elsa 3 Dispatch Workflow is followed by a node on `Done` gets that node run whatever
way the child ended.

**Why this priority**: The converted workflow silently stops, but only when the child faults.

**Independent Test**: Convert an awaited Dispatch Workflow followed by a node on `Done`, then run it with a child that
faults.

**Acceptance Scenarios**:

1. **Given** an Elsa 3 Dispatch Workflow whose `Done` leads to a node, **When** it is converted, **Then** `Done` maps to
   `Dispatched`, `Completed` and `Faulted`.
2. **Given** a child that faults, **When** the converted parent runs, **Then** the node on `Done` runs.

### Edge Cases

- **An Execute Workflow child suspends.** Elsa 3 with `WaitForCompletion` false continued at once, with a result of
  status `Running`. Elsa 4 always waits for the child. FR-008 warns about it, and no conversion keeps Elsa 3's early
  continue.
- **A child faults after writing outputs.** Elsa 3 resumed the parent with those outputs. Elsa 4 exposes no child
  outputs unless the child completed (spec 100), so `Output` is `{}`. A read of a member then gives `undefined`, where
  Elsa 3 gave the partial value or `undefined`. It does not throw, and it does not keep a stale value from an earlier
  run. FR-011 records this as an accepted difference.
- **A child is cancelled.** In Elsa 3 an awaited parent stayed suspended. In Elsa 4 the dispatch selects `Cancelled`.
  No Elsa 3 port maps to it:
  - in a Flowchart parent the branch ends there instead of hanging;
  - in a Sequence parent, which continues after any outcome but Break, the next step runs.

  This is an accepted difference (FR-011).
- **The child reads `ParentInstanceId`.** Elsa 3 added `ParentInstanceId` to every child's input. Elsa 4 does not, so a
  converted child that reads it gets nothing. This is an accepted difference (FR-011). To keep it, pass it as an
  explicit input.
- **The child start fails.** Elsa 3 threw and faulted the parent's activity. Elsa 4 selects `DispatchFailed`, which no
  Elsa 3 port maps to:
  - in a Flowchart parent the branch ends;
  - in a Sequence parent the next step runs.

  This specification does not change that. It is an accepted difference (FR-011).
- **A Sequence parent.** The `Done` mappings in FR-007 and FR-009 matter only in a Flowchart. A Sequence runs its next
  step after any dispatch outcome, so a faulted child already continued there, as in Elsa 3.
- **A blank `CorrelationId`.** Elsa 3 left the child uncorrelated. Elsa 4 gives it the parent's correlation id. This is
  unchanged (spec 236).
- **The child version.** Elsa 3 ran the child's published version at run time. Elsa 4 pins the exact executable at
  publish. This is unchanged (spec 236).
- **Output casing.** Output names pass through exactly as the child declares them, and a read must match exactly. Elsa 3
  handed the output over as a dictionary that ignores case, so a read with other casing, such as
  `getAddress().normalized`, also worked there. In Elsa 4 it reads `undefined`. This is an accepted difference
  (FR-011).

## Requirements *(mandatory)*

### Functional Requirements

**Elsa 4 runtime**

- **FR-001**: Dispatch Workflow MUST declare a new output, `Output`, typed as a JSON object. It has one property per
  output the completed child set: the output's name, exactly as the child declares it, mapped to the child's committed
  value, unchanged. A converted Elsa 3 `Result` variable (`Object`, `ObjectDictionary`) MUST accept the capture at
  publish.
- **FR-002**: `Output` holds the child's outputs only when the dispatch waited and the child completed (`Completed`).
  - On `Faulted`, `Cancelled` and `DispatchFailed` it MUST be `{}`. Elsa 3 always resumed a faulted parent with a
    non-null result, so a read of a member must not throw, and no earlier run's value may remain.
  - On `Dispatched` it MUST be absent, which leaves a capture's variable unchanged: Elsa 3 never set `Result` there.
- **FR-003**: `Output` MUST be built from the child's committed workflow output values. It MUST NOT be built from the
  diagnostics capture policy, so no diagnostics setting changes it.
  - An output marked sensitive, or required to be encrypted, or carrying a redaction mode or a retention policy (its value protection policy), or not stored inline, MUST be left out.
  - The `Output` contract description MUST state that protected and externally stored outputs are left out (ADR 0046
    V6: a declared loss).
  - When an output is left out, the dispatch MUST report one execution warning on resume (ADR 0046 V6: never
    silent):
    - code `dispatch.child-output-withheld`, severity Warning;
    - the left-out output names, sorted ordinally and joined with `", "`, under the `Details` key `outputs`, as
      `JavaScriptValueWrites` does for `paths`;
    - no value.
  - A completed child with no outputs gives `{}`.
  - The values MUST be replay-stable: a resumed or retried parent gets the same `Output` (spec 099 FR-008).
- **FR-004**: Dispatch Workflow MUST NOT declare a `Result` output. Its outputs are `ChildWorkflowExecutionId`, `Output`
  and `Status` (FR-004a).
  - The safe terminal result MUST stay in the activity's stored result as a member that is not an output: the status,
    the allow-listed fault and cancellation diagnostics (spec 100 FR-004 to FR-006), and the child-control transport.
    The whole-result read (`$result`) still reaches it, as it reaches `Result` today. That is accepted, because spec 100
    made these fields safe to cross to the parent.
  - It MUST no longer carry child output entries. The diagnostics-view outputs are removed, which closes #5851 on the
    initiative branch.
  - Spec 1245 supersedes the child-output and `Result`-output parts of three specs:
    - spec 096 (FR-003 and `contracts/dispatch-workflow.md`: the reserved `Result` output);
    - spec 099: its child-output capture through the runtime capture policy, the redacted entries kept with metadata,
      and the activity setting `Result`. In `spec.md` that is User Story 2 scenarios 2 and 3, User Story 3 and its
      scenario 4, User Story 4 scenario 4, FR-011, FR-012, FR-021, Key Entities, SC-004 and the capture-policy
      assumption. It is also the outputs and capture lines of `contracts/dispatch-wait-success.md`, and the `Result` row
      and redacted-entry rules of `data-model.md`;
    - spec 100: FR-004, FR-008 and FR-026 where they name `Result` or output capture, and the outputs lines of
      `contracts/dispatch-fault-cancellation.md`.

    Spec 099 FR-009 (the read uses only the child's durable workflow-output channel, after merging the terminal
    checkpoint's output changes) and FR-013 (fail closed) stay in force: `ReadValuesAsync` keeps both.

    Each of those specs gets one note under its status line that cites spec 1245 and lists its superseded parts. Their
    text is otherwise unchanged.
- **FR-004a**: Dispatch Workflow MUST declare a `Status` output, a string that is always produced.
  - Its value is the outcome the activity selected: `Dispatched`, `Completed`, `Faulted`, `Cancelled` or
    `DispatchFailed`.
  - It is the kernel's `DispatchResult.Status`.
  - The outcome routes the flow. `Status` lets a later step read what happened when several outcomes lead to the same
    node, which is what a converted Elsa 3 `Done` does.
- **FR-005**: The Dispatch Workflow designer surface MUST show `Output` and `Status` as capturable outputs and no longer
  show `Result`. Every consumer of the Dispatch outputs MUST be updated:
  - the activity contract surface baseline (`activity-contract-surface.baseline.json`, which
    `ActivityContractSurfaceSnapshotTests` checks);
  - the Dispatch Workflow `EXTENSION_POINTS.md` and `README.md`, which describe policy-safe outputs and redacted
    entries;
  - the dispatch tests that build or read `Result`.

**Converter: Dispatch Workflow**

- **FR-006**: An Elsa 3 Dispatch Workflow `Result` capture MUST convert to an Elsa 4 `Output` capture into the same
  variable, whatever `WaitForCompletion` is. This replaces the current `Lost("Result")` rule for Dispatch Workflow.
- **FR-007**: An Elsa 3 Dispatch Workflow's `Done` MUST map to `Dispatched`, `Completed` and `Faulted`.

**Converter: Execute Workflow**

- **FR-008**: An Elsa 3 Execute Workflow MUST convert to a Dispatch Workflow with `WaitForCompletion` literal true,
  whatever the Elsa 3 value. The existing `ELS3-BEHAVIOUR-EXECUTE-WORKFLOW-DURABLE` warning MUST be raised. When the
  Elsa 3 value is anything but literal true (unset, null, literal false or bound), the warning MUST also say that Elsa 4
  waits for a child that suspends where Elsa 3 continued. The warning MUST also say, in plain words with an example,
  that the child no longer shares the caller's HTTP request: it cannot read that request, and a Write HTTP Response in
  the child does not answer it (added 2026-12-10). Its guidance: move the request and response handling to the caller,
  and pass values as inputs and outputs.
- **FR-009**: An Elsa 3 Execute Workflow's `Done` MUST map to `Completed` and `Faulted`.
- **FR-010**: An Elsa 3 Execute Workflow `Result` capture MUST convert, and every read of the captured variable MUST
  convert with it. An Elsa 3 user cannot prepare for anything else: Execute Workflow declares only `Done`, and it has no
  output but `Result`. So a refusal would block the import with no fix on the Elsa 3 side.
  - The node captures `Output` into the same variable `V`.
  - Each read of `V` is rewritten to the Elsa 4 value it stood for. The rewrite reads the dispatch node's own outputs
    through activity-output parameters, as the converter already does for other activity results:

    | Elsa 3 read of `V` | Elsa 4 |
    |---|---|
    | `.Output`, `.Output.X` | `variables.V`, `variables.V.X` |
    | `.WorkflowInstanceId` | the node's `ChildWorkflowExecutionId` output |
    | `.Status` | `"Finished"`. Elsa 3 continued an awaited parent only once the child had finished, and a faulted child counts as finished; Elsa 4 always waits. |
    | `.SubStatus` | the node's `Status` output (FR-004a), mapped: `Completed` → `"Finished"`; `Faulted` and `DispatchFailed` → `"Faulted"`; `Cancelled` → `"Cancelled"` |
    | `.CorrelationId`, `.WorkflowDefinitionVersionId` | `null`, which is what Elsa 3 always held |
    | the whole value in a script (`toJson(getV())`, passing `getV()` on) | an object built from the rows above, with Elsa 3's keys: `{ WorkflowDefinitionVersionId, WorkflowInstanceId, CorrelationId, Status, SubStatus, Output }` |
    | the whole value bound directly into another activity's input | that binding becomes a JavaScript expression that builds the same object |

  - JavaScript reads convert in every row. A member written in brackets with a literal name (`getV()['Output']`) and
    optional chaining (`getV()?.Output?.X`) rewrite the same way as the dot form. A bracket with a computed name is an
    unknown member. In Liquid only `.Output` and `.Output.X` convert: the Liquid rewrite edits
    one member, and it has no inline form for the other rows.
  - In JavaScript a member read written directly on the read of `V` is matched as Elsa 3 matched it: the case of its
    first letter is ignored and the rest must match exactly. So `getV().output.X` converts as `getV().Output.X`, and `.workflowInstanceId`, `.status`,
    `.subStatus`, `.correlationId` and `.workflowDefinitionVersionId` convert as their rows. `.OUTPUT` and `.outPut`
    are other members. Elsa 3's script engine (Jint) finds a .NET member this way, so on the result object both
    spellings read the same property; on the bare dictionary, which ignores case, they also read the same entry
    (research R-1). Added after the implementation (#6465); Liquid keeps the exact spelling. A member read through a
    copy of the whole value (`const r = getV(); r.output`) is not rewritten: it reads the rebuilt object, which has
    Elsa 3's keys spelled exactly (FR-011).
  - Four cases are refused with `ELS3-ACTIVITY-OUTPUT-NOT-REPRESENTABLE`. The lost-output rule takes per-rule text for
    them, and the guidance names the read and the reason:
    - `V` has another writer, so its reads would see two shapes. A writer is any of these:
      - another capture;
      - a Set Variable node;
      - a declared initial value, meaning a `value` that is not absent, `null` or `""`. Elsa 3 read `init.Output.X`,
        and Elsa 4 would read `init.X`;
      - a script that calls `setV`, calls `setVariable('V', …)` with the literal name, or assigns to `V` or one of its
        members;
      - a computed-name write (`setVariable(expr, …)`) while `V` is in scope;
    - a read of any other member `X` of `V`. Elsa 3's result had no such member: the read gave a value only in the
      bare-dictionary shape, after a child that suspended, so the intent is ambiguous;
    - a Liquid read of `V` other than `.Output` or `.Output.X`, and a Liquid read of the node's result through the
      `Output` root (`Output.<node>.Result`);
    - a script that reads a variable by a computed name (`getVariable(expr)`, `variables[expr]`), when `V` is in its
      scope. Elsa 4 keeps such a read as a run-time lookup (spec 1222 FR-027), so it would get `Output`'s shape. The
      guidance says to read `V` by its literal name. The converter already refuses computed reads that can reach a
      loop-held variable in the same way.
  - The rows that read the node's outputs (`.WorkflowInstanceId`, `.SubStatus`, and the whole value) bind to the node
    that captured `V`, which the converter knows from the capture. It never looks the producer up by an output name.
    Other nodes that capture `Result` therefore cannot make the read ambiguous. These reads keep the converter's two
    activity-result checks, and each gets the FR-010 guidance:
    - the read and the node sit in different structural frames, for example a read inside a ForEach body after a
      top-level Execute Workflow (`CrossFrameReference`);
    - the node does not come before the read in node order (`UnresolvableReferenceShape`).

    `.Status` keeps the same two checks, because `"Finished"` holds only once the node has run (added in the
    implementation, PR #5999). The `.Output` rows read only the variable and are not affected.
  - For the node-output rows (`.WorkflowInstanceId`, `.SubStatus`, the whole value), a read where the dispatch has not definitely run before it is left to publish. The converter
    computes no availability, and publish already refuses a non-definite activity-output read
    (`ValueFlow/UnavailableProducer`). Elsa 3 read `V`'s earlier value there.

**Differences, tests and records**

- **FR-011**: The converter MUST NOT raise a warning for the following accepted differences, because whether they apply
  depends on how the child runs or how a script reads the value, not on the converted node. They MUST be recorded in the
  converter's mapping documentation (`extensions/Elsa3/src/Mapping/README.md`):
  - A faulted child's outputs are not carried: `Output` is `{}` (FR-002). Elsa 3 resumed the parent with the partial
    outputs.
  - A cancelled child selects `Cancelled`, which ends a Flowchart branch and continues a Sequence; Elsa 3 left an awaited
    parent suspended.
  - A failed child start selects `DispatchFailed`, with the same Flowchart and Sequence behaviour; Elsa 3 faulted the
    parent's activity.
  - The child gets no `ParentInstanceId` input.
  - After a waited child that suspended, Elsa 3 set `Result` to the bare output dictionary. In that run
    `getV().Output.X` and `.SubStatus` read `undefined`. The converted reads return the child's value and
    `"Finished"`.
  - An output read must match the output name's case.
  - A member read spelled with a lower-case first letter (`getV().output.X`) returns the same value as the upper-case
    spelling. Elsa 3 read `undefined` there once the parent had itself suspended and resumed between the capture and
    the read: the variable then held the stored JSON of the result, whose keys match case exactly (#6465).
  - A `.Status` read binds no node output, so publish cannot refuse it on a path where the node may not have run (after
    a branch that skips it). It reads `"Finished"` there, where Elsa 3 read `V`'s earlier value (added in the
    implementation, PR #5999).
- **FR-010a** (added 2026-12-24, Sipke's decision of 2026-12-08 on #6469): the rebuilt whole value MUST also give each
  member under its lower-case first letter, so `const r = getV(); r.output.X` and `const { output } = getV()` read what
  Elsa 3 read. Those spellings MUST NOT appear in `toJson`, `JSON.stringify`, `Object.keys`, `Object.getOwnPropertyNames`,
  `for…in`, spread or `Object.assign`. Members of the child's output keep their exact spelling. This replaces the
  accepted difference FR-011 recorded for a copied value.
- **FR-011a**: Spec 236's member map (`specs/236-elsa3-activity-map/member-map.md`) MUST be amended in place for the
  `DispatchWorkflow.Result`, `DispatchWorkflow outcome Done` and `ExecuteWorkflow → DispatchWorkflow` rows, and the
  null-member row for `ExecuteWorkflow.WaitForCompletion`, citing spec 1245, as spec 258 amended the Event row.
- **FR-012**: Converter tests MUST cover each FR-006 to FR-010 case. Runtime tests MUST cover FR-001 to FR-004 on the
  current core, including restart of a waiting parent, where the existing waited-dispatch tests already run.
- **FR-028** (added 2026-12-10, Joey's decision): Dispatch Workflow MUST NOT have a
  `CancelChildOnParentCancellation` input. This amends spec 100 FR-010 and FR-019 and spec 1242 FR-012.
  - **The problem.** `acme-order-intake` waits for `acme-credit-check`. With the input off, cancelling the intake left
    the credit check running with nobody to read its result. Elsa 3 behaved that way, so the converter turned the
    input off on every converted call. On the kernel an independent waited child could not tell its parent that an
    operator had cancelled it, and the parent waited for ever.
  - A child a workflow waits for MUST be cancelled when that workflow, or the waiting activity, is cancelled.
  - A child that is not waited for stays independent of its parent, as before.
  - A workflow published before this change may still carry the input. On the kernel host a literal `true` is
    accepted and ignored, because that is what the host does, and so is a literal `false` on a dispatch that does
    not wait (Wait for completion unset, null or a literal `false`). Any other value is refused when the workflow is
    published or started, with what the author can do: import the Elsa 3 workflow again, or remove the input from
    the activity in the workflow's JSON. Studio no longer shows the input.
  - The converter MUST emit no such input, and MUST raise the warning
    `ELS3-BEHAVIOUR-WAITED-CHILD-CANCELLED-WITH-PARENT` on every ExecuteWorkflow, and on a DispatchWorkflow or
    BulkDispatchWorkflows that waits or whose wait is an expression (not on one that certainly does not wait: Elsa 3's
    default for DispatchWorkflow, or a literal false). The guidance: start the child without waiting when it must
    finish whatever happens to its caller; an Execute Workflow is replaced by a Dispatch Workflow for that. This is an exception to FR-011: the difference changes what a cancel does, so the author must see it.
  - The current core keeps recording the effective policy on each dispatch (spec 100 FR-011): enabled for a waited
    dispatch, disabled for fire-and-forget.
- **FR-013**: The S-15 ledger MUST be updated in the S-15 session, not in this PR.
  - The adjusted dispatch root no longer needs its `result` capture removed.
  - The Execute Workflow root's whole-value read converts (FR-010). The root also sets `workflowDefinitionId` from a
    script, which Elsa 4 refuses because it pins the child at publish.
  - On 2026-11-26 the coordinator approved an adjusted copy that sets the child id as a literal. No other edit is
    needed in the root. The suite also waits on #5818.
  - Any other adjusted copy needs the coordinator's approval.

### Key Entities

- **Dispatch status** (`Status`): the selected outcome's name, as a string.
- **Dispatch output object** (`Output`): the completed child's named outputs, name → JSON value, without outputs whose
  value policy protects them (FR-003). Its shape is the kernel's `DispatchResult.Output`.
- **Terminal result** (stored, not an output): the child execution id, the terminal status, the allow-listed
  diagnostics and the child-control transport. It holds no child output entries.

## Raised with #4229

These pieces sit on the kernel path. This specification does not build them. Without them, the conversions here run on
the current core but are refused or behave differently on the kernel:

1. **Map `Output` to the Native result.** Done (#6722). The kernel's Dispatch Workflow has the designer's outputs:
   `Output`, `Status` and `ChildWorkflowExecutionId`, and no `Result` (the mapper's `Result` rule is gone; a read of
   `Result` is refused as a result the activity does not have).
   - `Output` is the child's outputs after a child that completed, and `{}` after one that faulted or was cancelled.
   - `Output` is absent on `Dispatched`, so a capture of it writes nothing.
   - `Status` reads `Completed` for a child that completed, after the outcome; the Native model no longer passes the
     foundation's `Finished` on.
   - `ChildWorkflowExecutionId` is the child's run, with or without a wait.
   - A start that fails (the definition is not published, or several channels serve it) still faults the activity on
     the kernel (`dispatch.unpublished`, `dispatch.ambiguous`); it does not complete with `DispatchFailed`.
2. **Children on PostgreSQL, and `Children: true` on the Workbench Core Preview.** The #5794 description names this
   slice "PostgreSQL child workflows (Dispatch)". It is not filed yet. Until it lands, the Workbench refuses Dispatch at
   publish whenever the Core Preview publications are on.
3. **`CorrelationId` on kernel dispatch.** Done (#6723): the child starts with the bound correlation id, or with its
   parent's when none is bound or it is blank, as on the current core. An id over 1,024 UTF-8 bytes faults the Dispatch
   Workflow with `dispatch.input.invalid`. Before, the kernel refused any bound correlation id ("this host starts a child
   without a correlation id"). Both S-15 roots bind one, as does every converted Elsa 3 dispatch that sets it.
4. **`CancelChildOnParentCancellation` on kernel dispatch.** Settled by removing the input (FR-028, 2026-12-10).
   The converter used to emit `false`, because Elsa 3 never cancelled a child with its parent (spec 236), and the
   kernel refused every value but null or true. Now there is no such input: a waited child is its parent's own on
   every host, and the parent is told of every end of the child, an operator's cancel included.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: Both Problem section examples convert with no diagnostic other than existing ones, and their reads
  return the child's values when run. Each FR-010 table row and each refusal has a converter test, and each row has a
  run-time test.
- **SC-002**: With the `result` capture restored in the adjusted S-15 dispatch root, every output assertion in
  `dispatch-workflow-awaitCompletion` and `dispatch-workflow-handling-input-output` passes on the default Workbench,
  once #5818 is fixed. With the literal child id in the adjusted Execute Workflow root, every assertion in
  `composition/execute-workflow` passes, also once #5818 is fixed: its child has the same busy-wait script.
- **SC-003**: 100% of the FR-001 to FR-004 cases pass on the current core with the real workflow output source and
  default diagnostics settings, including a waiting parent that resumes after a restart.
- **SC-004**: No existing waited-dispatch, Dispatch Workflow contract or Elsa 3 converter test changes behaviour, except
  the tests that read the removed `Result` output or its output entries, the tests that pin the old `Lost("Result")`
  rule, the old `Done` mapping, the carried `WaitForCompletion` value of
  Execute Workflow, and the Execute Workflow durable-warning tests (the warning moves into the rewrite and gains a
  sentence).

## Assumptions

- The default runtime on the initiative branch, and on main until #4229's K13 switch, is the current core. Its waited
  Dispatch Workflow reads the child's committed outputs when the child completes (spec 099 FR-009), so the values exist.
  FR-003 replaces the policy-filtered read with a read of the values themselves.
- An output that is absent leaves its capture's variable unchanged (`RuntimeOutputCaptureProjector`). Elsa 3 behaved
  the same way when it never set `Result` (`Dispatched`).
- Pre-stable: the Dispatch Workflow contract gains `Output` and `Status` and loses `Result`, with no compatibility
  work.
- Execute Workflow's in-process, synchronous run is not kept. The child is a durable dispatch (spec 236), and the
  existing behaviour warning says so.
