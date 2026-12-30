# Elsa3.Mapping

Converts Elsa 3 workflow definitions to Elsa 4 Design state. The single-definition import and the Elsa 3 collection
import both use one converter, `IElsa3DefinitionConverter`. Start-time reconciliation (spec 235,
[`Elsa3JsonReconciliation`](../Activities/Design/Import/Reconciliation/README.md)) runs the collection import on a
folder of Elsa 3 exports at engine start, so it converts exactly as the collection import does. The
decision record for every Elsa 3 member is
[`member-map.md`](member-map.md); flowchart
connections follow [`specs/239-elsa3-flowchart-connections`](https://github.com/elsa-workflows/elsa-foundation/blob/2e994579112fb01293ac4055591416990131a8bb/specs/239-elsa3-flowchart-connections/spec.md).

## Portable null policies

The engineer option `Elsa3MappingOptions.ApplyElsa3NullPolicies` (also exposed by `Elsa3MappingFeature`) defaults to
true and records both `strategyOptions.nullHandling.defaultOnNull` and `undefinedAsNull`. Turning it off records
native Elsa 4 rules. Native authored workflows leave both policies off. The report includes `ELS3-NULL-POLICIES`.
See [workflow definition values](../../../../docs/reference/workflow-definition-values.md) for each policy's runtime
before/after examples, export/import behavior and diagnostics. These are configuration settings, not Studio controls.

A variable without a starting value starts at null, and an optional workflow input that the caller leaves out reads
null, whatever the type; a date, time, duration or Guid needs no declared default. Elsa 3.6.3 exposes neither
requiredness nor default on its workflow input definitions, so converted inputs are optional and accept null.

## Pipeline

A conversion clones the definition, so the caller's object is never changed, then runs four stages:

1. **Normalize** (`Elsa3ActivityNormalizer`), node by node:
   - resolves the node's Elsa 4 activity;
   - applies the member rules of its map entry: renames, defaults, removed and lost members, narrowed contracts and
     runtime-difference warnings;
   - runs the entry's rewrite strategy;
   - routes port children (`then`, `body`, `cases[].activity`, …) to the Elsa 4 child slots.

   Once every node is normalized, each flowchart's connections become Elsa 4 connections, innermost flowchart first
   (`Elsa3FlowchartGraphBuilder`, see "Flowcharts" below).
2. **Collect and lower** value flow: memory references, `getVariable`, `getInput` and loop values become Elsa 4
   bindings. This stage runs only when normalization reported no error.
3. **Map** to `WorkflowDefinitionState`, giving each container the native structure of its Elsa 4 activity (Sequence,
   Flowchart, If, loops, Parallel, Switch).
4. **Report** diagnostics, ordered by (JSON path, code).

Nothing throws for input or catalog content. Every cause is a diagnostic:
- `ELS3-ACTIVITY-*` errors make the item unconvertible;
- `ELS3-BEHAVIOUR-*` warnings mean it converts, but Elsa 4 behaves differently at run time;
- `VF-IMP-*` are value-flow errors;
- `ELS3-VARIABLE-TYPE-UNREGISTERED` (an info) names a variable's custom type that Elsa 4 does not register (#5666);
- `ELS3-STORAGE-DRIVER-REQUIRED` (an info) names a variable, input or output on a custom Elsa 3 storage driver, which the
  Elsa 4 host must register;
- `ELS3-BEHAVIOUR-OBJECT-AS-TEXT` (a warning) is a script that turns a value into text when the value can be a JSON
  object (#6676). `ELS3-BEHAVIOUR-LIQUID-FILE-MEMBER` (a warning) is a Liquid template that reads a member of an uploaded
  file, which was nothing in Elsa 3's Liquid;
- `ELS3-UNTYPED-RESULT` (an error) is an untyped activity result bound to a typed input whose kind is not known to match
  (spec 1228 US6, #4898); `ELS3-SCRIPT-OUTCOME-*` are about a script's computed outcomes;
- `ELS3-JS-HOST-FUNCTION-MISSING` (an error) is a script's call or value reference of a global that a registered host
  function could provide but none does (spec 1237 FR-016a);
- `ELS3-NULL-POLICIES` (an info) records the null and undefined policies of the converted workflow.

The codes are constants in `Elsa3.Models.Elsa3ActivityDiagnosticCodes` and `Elsa3ImportDiagnosticCodes`; no code is
emitted as an inline literal.

A component diagnostic names its component as data, in the `ComponentName` metadata entry
(`Elsa3.Models.Elsa3MigrationDiagnosticMetadataKeys.ComponentName`), so migration tooling never parses a message (spec
1237 FR-016a): the Elsa 3 activity type of `ELS3-ACTIVITY-UNMAPPED-TYPE`, the type name of
`ELS3-VARIABLE-TYPE-UNREGISTERED` (the innermost unregistered element type of a collection), the function name of
`ELS3-JS-HOST-FUNCTION-MISSING`, and the key to register of `ELS3-STORAGE-DRIVER-REQUIRED`. Messages and guidance
name causes and identities (definition, type, function and member names), never input text: no literal value, script
body, variable default or setting value (spec 1237 FR-019).

## Which Elsa 4 activity a node becomes

The resolver tries these in order, and the first match wins:

1. A plan replacement (a reusable reference in a collection).
2. The built-in map (`Elsa3BuiltInActivityMap`).
3. An Elsa 4 CLR activity marked `[ReplacesActivityType("Acme.SendInvoice")]`, read from the catalog. Two claimants →
   `ELS3-ACTIVITY-AMBIGUOUS-ALIAS`.
4. The Elsa 3 type used verbatim as a catalog key.
5. Otherwise `ELS3-ACTIVITY-UNMAPPED-TYPE`.

A catalog target takes its highest valid-SemVer version; the Elsa 3 integer version never selects it.

## Behaviour worth knowing

- **Workflow options** (#6068). Each option of an Elsa 3.6.3 workflow converts or is reported:
  - `incidentStrategyType`: `FaultStrategy` becomes `Fault` and `ContinueWithIncidentsStrategy` becomes
    `ContinueWithIncidents`, fixed on the workflow. Any other type is `ELS3-ACTIVITY-WORKFLOW-OPTION-UNSUPPORTED`. A
    workflow without one takes the default of the Elsa 4 host that publishes it, as it took the Elsa 3 host's; the
    [readiness page](../../../../docs/reference/elsa3-migration-readiness.md#incident-handling) says how to match it.
  - `activationStrategyType`: Always, or none, converts to a workflow without a strategy. Singleton, Correlated singleton
    and Correlation become the Elsa 4 [strategy](../../../../website/docs/essentials/activation-strategies.md) of the same
    name, with warning `ELS3-BEHAVIOUR-ACTIVATION-STRATEGY-LIMITS-DIFFER`: Elsa 4 also applies the strategy to runs that
    another workflow dispatches, where Elsa 3 let each of them start. The last two also refuse a start without a
    correlation id, where in Elsa 3 any active run of the workflow blocked it, and compare the id a run started with, not
    one it was given later. Correlation only sees runs of workflows that use Correlation too, where Elsa 3's saw every
    workflow's runs. A custom strategy is `ELS3-ACTIVITY-WORKFLOW-OPTION-UNSUPPORTED`.
  - `commitStrategyName`: converts with warning `ELS3-BEHAVIOUR-COMMIT-STRATEGY-NOT-CARRIED`. Elsa 4 saves a run's state
    at the points its persistence mode sets; `Durable` saves after every activity, as Elsa 3's `ActivityExecuted` did.
    An activity's own commit strategy gives the same warning on the activity.
  - `customProperties.logPersistenceConfig` (before Elsa 3.3 `logPersistenceMode`), which chooses the values the log keeps,
    on the workflow or on an activity: converts with warning `ELS3-BEHAVIOUR-LOG-PERSISTENCE-NOT-CARRIED`. Elsa 4 records
    no values of a published workflow until someone turns it on. `Inherit` chooses nothing and gives no warning.
  - `activityCategory`: the imported activity's category, from the definition's oldest version like its display name.
    Both are part of the activity definition's identity, so a newer version's category does not change it; a version
    with another category gets the info `ELS3-REUSABLE-CATEGORY-FROM-OLDEST-VERSION`. Without one the category is
    `Elsa 3 reusable workflows`.
  - `autoUpdateConsumingWorkflows` on a reusable workflow: converts with warning `ELS3-BEHAVIOUR-CONSUMERS-PINNED`. Elsa 4
    keeps a published workflow on the activity version it was published with.
  - `usableAsActivity` decides whether the workflow imports as a reusable activity (spec 246). A reusable workflow
    imports as an activity only, and its incident, activation and commit strategies are not read: Elsa 3 ignored them
    when the workflow ran as an activity, and the calling workflow's strategies apply in Elsa 4 too. The import can be
    asked to [create a workflow for it too](#a-reusable-workflow-that-is-also-started-by-its-id).
- **Variable expressions** (#3201). An Elsa 3 `Variable` expression reads the variable's declared id, using the
  nearest enclosing container's scope or workflow scope. Its embedded name and storage-driver metadata do not
  select another variable. Missing, ambiguous, malformed and out-of-scope references are refused during import;
  generated projection IDs do not satisfy a missing source declaration. The selected declaration's actual value type
  must fit the input. A dynamic variable read into a typed input needs compatible producer kinds and a preceding
  sequence capture. Future or conditional captures alone cannot establish compatibility; competing explicit or script
  writes invalidate that proof.
- **Output capture.**
  - An Elsa 3 output captured into a **workflow** variable becomes an Elsa 4 `Variable` output binding, so readers of
    the variable see the value.
  - A capture into a container variable is `ELS3-ACTIVITY-OUTPUT-NOT-REPRESENTABLE`; Elsa 4 captures into workflow
    scope only.
  - A loop that stores its current value in a variable, of the workflow or of a container, gets a first step in its body
    that sets the variable to the loop's `index` or `currentItem`, converted to the variable's type as Elsa 3 did. So the
    body reads it, and the last pass's value stays in it after the loop (#6932).
- **Event waits.** Elsa 3 kept the run's own correlation id with an Event wait: an event published with a correlation id
  resumed only runs with that id. The converted Event reads the run's id into its `CorrelationId` input.
  A workflow that starts on the event gets the published correlation id, as in Elsa 3 (spec 1259).
- **Dispatch Workflow and Execute Workflow** (spec 1245). Both become an Elsa 4 Dispatch Workflow, whose outputs are
  `ChildWorkflowExecutionId`, `Status` (the selected outcome's name) and `Output` (the completed child's named outputs;
  `{}` after a faulted, cancelled or failed child; absent on `Dispatched`).
  - **A waited child is cancelled with its caller** (spec 1245 FR-028): Elsa 4's Dispatch Workflow has no Cancel child
    on parent cancellation, so nothing is emitted for it. Every Execute Workflow, and a Dispatch Workflow that waits
    or whose wait is an expression, gets warning `ELS3-BEHAVIOUR-WAITED-CHILD-CANCELLED-WITH-PARENT`: Elsa 3 left the
    child running when its caller was cancelled.
  - **A `WorkflowDefinitionId` given by an expression** (spec 1255): it converts as the Elsa 4 target expression, with
    warning `ELS3-BEHAVIOUR-DISPATCH-TARGET-COMPUTED`. Elsa 4 chooses the workflow when the step runs, as Elsa 3 did,
    and starts the version published at that moment. The conversion cannot check the workflow or the inputs passed to
    it, so a literal `Input` map is carried as written. An empty expression is `ELS3-ACTIVITY-VALUE-OUTSIDE-CONTRACT`.
    The migration report lists the step under `computedTargets`.
  - **Dispatch Workflow `Result`** (FR-006): an awaited Elsa 3 dispatch's `Result` was the child's output dictionary, so a
    capture becomes an `Output` capture into the same variable, whatever `WaitForCompletion` is. Not awaited, Elsa 3
    never set it; Elsa 4 leaves `Output` absent there, so the variable keeps its value.
  - **Execute Workflow always waits** (FR-008): `WaitForCompletion` is literal `true` whatever the Elsa 3 value, with one
    `ELS3-BEHAVIOUR-EXECUTE-WORKFLOW-DURABLE` warning. Unless the Elsa 3 value was literal true it adds that Elsa 4 waits
    for a child that suspends, where Elsa 3 continued (Elsa 3 ran an unset value as false). The warning also says that
    the child no longer shares the caller's HTTP request: it cannot read it, and a Write HTTP Response in the child
    does not answer it.
  - **Execute Workflow `Result`** (FR-010): Elsa 3's value was an `ExecuteWorkflowResult` wrapping the output. The node
    captures `Output` into the same variable `V`, and every read of `V` becomes the Elsa 4 value it stood for:

    | Elsa 3 read of `V` | Elsa 4 |
    |---|---|
    | `.Output`, `.Output.X` | `variables.V`, `variables.V.X` |
    | `.WorkflowInstanceId` | the node's `ChildWorkflowExecutionId` output |
    | `.Status` | `"Finished"` |
    | `.SubStatus` | the node's `Status` output: `Completed` → `"Finished"`; `Faulted`, `DispatchFailed` → `"Faulted"`; `Cancelled` → `"Cancelled"` |
    | `.CorrelationId`, `.WorkflowDefinitionVersionId` | `null` |
    | the whole value in a script | an object with Elsa 3's keys built from the rows above |
    | the whole value bound into another input | a JavaScript expression that builds that object |

    JavaScript reads convert in every row, through `getV()`, `variables.V` or a literal `getVariable('V')`, in dot,
    literal-bracket or optional-chaining form. A JavaScript member written directly on the read of `V` matches as
    Elsa 3's script engine matched it: the case of its first letter is ignored and the rest must match, so
    `getV().output.X` converts as `getV().Output.X` and `.OUTPUT` is another member (#6465). Liquid converts only `.Output` and `.Output.X`,
    spelled exactly. The node-output rows bind
    to the capturing node, which must run before the read in the same container (`VF-IMP-003`,
    `VF-IMP-004` otherwise); `.Status` keeps the same two checks. A node-output read where the node may not have run
    is refused at publish (`ValueFlow/UnavailableProducer`). A `.Status` read binds nothing, so on a path where the
    node may not have run (after a branch that skips it) it reads `"Finished"` where Elsa 3 read `V`'s earlier value.
    `ELS3-ACTIVITY-OUTPUT-NOT-REPRESENTABLE` refuses: a variable with another writer
    (another capture, a Set Variable, a declared initial value, or a script that calls `setV`, `setVariable('V', …)`,
    assigns `V` or a member of it, or writes a variable by a computed name); any other member of `V`; any other Liquid
    read of `V`, or a Liquid read of the node's result through the `Output` root; a script that reads a variable by
    a computed name while `V` is in its scope; and, beyond the spec, a `Result` captured into a memory slot that is no
    declared workflow variable, whose reads could not be rewritten.
  - **`Done`** (FR-007, FR-009): Dispatch Workflow's `Done` maps to `Dispatched`, `Completed` and `Faulted`; Execute
    Workflow's to `Completed` and `Faulted`. Elsa 3 continued after a child that faulted. `Cancelled` and
    `DispatchFailed` stay unmapped.
  - **Accepted differences** (FR-011; no warning, since they depend on how the child runs or how a script reads):
    - a faulted child's outputs are not carried: `Output` is `{}`, where Elsa 3 resumed with the partial outputs;
    - a cancelled child selects `Cancelled`: a Flowchart branch ends there and a Sequence runs its next step, where
      Elsa 3 left an awaited parent suspended;
    - a failed child start selects `DispatchFailed`, with the same Flowchart and Sequence behaviour, where Elsa 3
      faulted the parent's activity;
    - the child gets no `ParentInstanceId` input; pass it as an explicit input to keep it;
    - after a waited child that suspended, Elsa 3 set an Execute Workflow `Result` to the bare output dictionary, where
      `.Output.X` and `.SubStatus` read `undefined`; the converted reads return the child's value and `"Finished"`;
    - an output read must match the output name's case; Elsa 3's dictionary ignored case;
    - a member read with a lower-case first letter (`getV().output.X`) returns the same value as `.Output.X`; Elsa 3
      read `undefined` there once the parent had itself suspended and resumed between the capture and the read;
    - a `.Status` read on a path where the node may not have run (after a branch that skips it) reads `"Finished"`,
      where Elsa 3 read `V`'s earlier value.
- **Variable starting values** (spec 264). Elsa 3 stored a variable's starting value as text and converted it to the
  variable's type when the workflow started. The converter applies that rule, through Elsa 4's object converter, and
  carries the result as a `Literal`:
  - no value, or a blank one whatever the type (#6703) → no starting value (the variable starts empty);
  - `Object` → the text, unparsed, even when it is JSON;
  - `String`, primitives and enums → the text converted to the type (`"5"` → `5`, `"true"` → `true`);
  - a collection (`List<T>`, `T[]` or an array flag) whose element type Elsa 4 knows → a JSON array. The variable is
    `T` with collection kind List or Array. Every item must be JSON of `T`, read as Elsa 3 read it (enums by name,
    property names case-insensitive) and written for Elsa 4 as plain JSON (an enum as its number). As in Elsa 3, a
    number written as a string (`["5"]` for `List<Int32>`) does not convert;
  - `ObjectDictionary` and `HttpHeaders` → `Object` holding a JSON object;
  - any other type Elsa 4 does not know (a nested collection such as `List<List<String>>`, `ObjectDictionary[]`, a
    custom class or an unregistered enum) → `Object`. A JSON starting value (`{…}` or `[…]`) is held as parsed JSON,
    exactly as written: Elsa 3 deserialized it case-insensitively and wrote camelCase names, but `Object` keeps the
    names as the author wrote them (`{"ID":1}` stays `ID`).

  A custom type Elsa 4 does not register (the type itself, or the innermost element of a collection of it, such as
  `Acme.Orders.OrderDto` or `List<Acme.Orders.OrderDto>`) gets the info `ELS3-VARIABLE-TYPE-UNREGISTERED`, naming the
  variable and the type: its Elsa 4 type is Any until an Elsa 4 feature registers the type and the workflow is converted
  again (#5666). The converter looks the Elsa 3 name up in Elsa 4's registry, as an alias or as the full name of a
  registered type, and otherwise loads it as an assembly-qualified CLR name. The info is raised even when the variable
  is also refused, so every custom type is reported. A nesting Elsa 4 cannot express (`List<List<String>>`,
  `ObjectDictionary[]`) gets none, and neither do Elsa 3's JSON types (`JsonElement`, `JsonNode`, `JsonObject`,
  `JsonArray`, `ExpandoObject`), which Any holds faithfully.

  Workflow and container variables, inputs and outputs keep their storage, reusable workflow or not. The default
  `WorkflowInstanceStorageDriver` and the obsolete `WorkflowStorageDriver` become the default storage, with the workflow
  instance. The Memory driver becomes `elsa.memory`: both lose the value when the workflow waits, and start again from the
  declared default. Any other driver keeps its type name, without the assembly, as the key of the driver that the Elsa 4
  host must register, reported as `ELS3-STORAGE-DRIVER-REQUIRED`. The finding carries `VariableName`, `InputName` or
  `OutputName`, `StorageDriverType` (the trimmed Elsa 3 driver type) and `ComponentName` (the key) as metadata.
  [Elsa 3 storage drivers](../../../../docs/migration/elsa3-storage-drivers.md) shows how to port one.

  An uploaded-file type (`FormFile`, `IFormFile`, any namespace) converts to Elsa 4's `File` kind, and a list or array
  of one (`FormFile[]`, `List<IFormFile>`, the array flag, a CLR `List`1[[…IFormFile…]]`) to a `File` list or array
  (spec 1247). A `File` is JSON whose `name`, `fileName`, `contentType` and `length` match `IFormFile`'s members; its
  bytes are stored inline as Base64, and a script sees the file without them. A starting value on such a variable is refused: a file comes only from an upload.
  `Stream`, `byte[]` (or `Byte` with the array flag), and a file inside another shape (nested, or in a dictionary) are
  refused with or without a starting value: a stream is live and cannot be stored, and Elsa 4 has no bytes type. The
  guidance works in Elsa 3: keep an upload in a `FormFile` variable, or bytes as Base64 text in a `String` variable.

  Text is never split on commas. `ELS3-ACTIVITY-VARIABLE-VALUE-UNCONVERTIBLE` refuses, with the exact fix, a starting
  value that:
  - is not a JSON array for a collection whose element type Elsa 4 knows (the guidance shows the array the author most likely meant: `a, b` →
    `["a","b"]`);
  - has an item that does not convert to the element type;
  - is not a JSON object for a dictionary;
  - does not convert to its scalar type (`"abc"` for an `Int32`, which Elsa 3 silently started as `0`);
  - is not a JSON object or array (`42` included), on a type Elsa 4 does not know: Elsa 3 converted such a value in a
    way the converter cannot know.

  Any other variable with no starting value converts.
- **HttpEndpoint files and upload limits** (spec 1247). `Files` and `File` carry to the Elsa 4 outputs of the same name,
  and `FileSizeLimit`, `AllowedFileExtensions`, `BlockedFileExtensions` and `AllowedMimeTypes` to the same inputs, which
  Elsa 4 checks before the workflow starts, answering 413 or 415 with Elsa 3's message. `ParsedContent` holds a form
  post's fields, as in Elsa 3. The `File too large`, `Invalid file extension` and `Invalid file MIME type` outcomes stay
  refused (#1115). On an endpoint that takes files, a `RequestSizeLimit` or `FileSizeLimit` above 1 MiB, the bound Elsa 4
  holds an upload inline by default, is kept and warned with `ELS3-BEHAVIOUR-UPLOAD-ABOVE-INLINE`: uploads that large
  become that much workflow state.
- **HttpEndpoint headers and query string.** A captured `Headers` or `QueryStringData` gets a synthesized `set` node
  right after the endpoint. It rebuilds the Elsa 3 shape from Elsa 4's `Request` output (one value → string, several →
  array) into the captured variable, or into `http.{node}.headers` / `.query` for a bare memory slot. The
  endpoint must sit in a list of activities (a Sequence or a Flowchart) so that a node can follow it; in a Flowchart the
  node is connected between the endpoint and the endpoint's former successors.
- **Defaults and required inputs.** A WriteLine without text gets `text = ""`, because Elsa 3 writes an empty line. An
  R2 default counts as bound even when it is blank. Any other required Elsa 4 input with no Elsa 3 value is
  `ELS3-ACTIVITY-REQUIRED-INPUT-UNBOUND`.
- **Null members (spec 267).** Elsa 3's exporter writes `null` for every member the author never set. A null member
  converts to what the Elsa 3 runtime ran the activity with, as each map rule records (`OnNull`):
  - Elsa 3 ran with null and the Elsa 4 input accepts null: a `Literal` holding null (RunJavaScript's
    `possibleOutcomes`, HttpEndpoint's `Policy`, …).
  - Elsa 3 ran with a value Elsa 4's default equals: no binding (If's `Condition`, …).
  - Elsa 3 ran with a value Elsa 4's default differs from: that value, as for an absent member (R2), plus
    FlowSendHttpRequest's `[200]` and an empty string for Correlate and SetName, which Elsa 4 reads as clearing them.
  - Elsa 4 cannot reproduce or represent what Elsa 3 did: `ELS3-ACTIVITY-NULL-UNCONVERTIBLE`, naming the member and why
    (For's `step` ran as 0, ForEach's `items` and the header members faulted, a SendHttpRequest with content and a
    null content type sent no body, a required member rejected the activity). A null SetVariable or SetOutput value
    converts to a literal holding null.

  A null output is captured by nothing, and a null member of an activity resolved by name gets no binding. An input
  holding a literal null follows that table except for the named declared-default corrections below. So does a typed
  literal with no value at all (`"expression": { "type": "Literal" }`), which Elsa 3 read as null. Any `typeName` makes
  it typed, whatever its JSON kind (`null` or a number too), because Elsa 3's `InputJsonConverter` checked only that
  one was there; without a `typeName` Elsa 3 read no input, and the value-less literal converts as it does with no
  memory reference. Elsa 3 never read an input's `memoryReference`, so one beside such a literal is dropped (#6320),
  and an input with only a `memoryReference` converts as a null member (#6434). A value-less literal with an escaped
  half of a character outside the Basic Multilingual Plane stays as written, because Elsa 3 could not load it. Nothing
  above reports a warning, except one case (#3293). On an alias or a verbatim catalog key, Elsa 3 ran a null with its
  own activity's default, which the conversion cannot see. Where the Elsa 4 input declares a default, the member
  converts with `ELS3-BEHAVIOUR-NULL-TAKES-ELSA4-DEFAULT`, which names that default and says what to set to keep Elsa
  3's value: the member in the Elsa 3 workflow, or the input on the converted activity.
- **`canStartWorkflow` on a non-trigger** (a WriteLine, SetVariable, …) only picks a flowchart's start node, as in Elsa 3
  when no trigger fired. It is dropped after that, without a diagnostic. HttpEndpoint and Event carry the flag; Cron and
  Timer require it.
- **`runAsynchronously`** is dropped on a built-in activity. Elsa 3 read it only for an activity of kind Task: the HTTP
  requests and the workflow dispatches, which Elsa 4 never runs in line. On an activity from another module it reports
  `ELS3-BEHAVIOUR-RUN-ASYNCHRONOUSLY-NOT-CARRIED`: its Elsa 4 class declares `[Background]` or not.
- **Declared types.** Value-flow lowering compares a value with the Elsa 4 member in the shape normalization gave it:
  `HttpStatusCode` is an integer, `HttpHeaders` a dictionary of string arrays, `ObjectDictionary` a dictionary, and
  `List<T>` a list of `T`. A declared type that still does not fit is `VF-IMP-008`. A lowered expression declares the
  Elsa 3 type as its result type, except for a JSON member (`JsonElement`, `Object`, `Any`), for every activity: it
  accepts any value, so the expression declares the member's own type, which publication requires verbatim. A script
  bound to a JSON member must therefore be declared untyped in Elsa 3 (`Object`, or a list or dictionary of objects):
  Elsa 3 converted a typed declaration's result (`Int32` turns `"5"` into 5), and Elsa 4 would take the value as
  returned, so a typed declaration is `VF-IMP-008`.
- **Script results into typed inputs** (spec 1228 US6). A RunJavaScript result has no declared type. Elsa 3 coerced it
  into a boolean, string or number input whatever it was (`"true"` and `1` became `true`, a fraction was rounded);
  Elsa 4 converts only a JSON value of the matching kind. The import infers the kind from the script's completion value
  and its top-level returns (literals, comparisons, `!`, template strings, `Boolean(…)`, `String(…)`, `Number(…)`,
  `Math.round(…)`, …) and keeps the binding only when it matches the input (for an integral input, an integer; for a decimal input, an integer or
  a fraction literal, since Elsa 3 converted a computed fraction at 15 significant digits). Any
  other or unknown kind is `ELS3-UNTYPED-RESULT`, with guidance to state the kind in the script.
- **Other untyped results into typed inputs** (#4898). The same check covers every untyped activity result, read
  through the untyped (`Object`) workflow variable it is captured into: a ForEach's current item,
  an Event's payload, HTTP request or response data, any other `Object` output. Nothing in the definition shows their
  kind, so a binding to a boolean, string or number input is `ELS3-UNTYPED-RESULT`, with guidance to convert the value
  in a JavaScript expression (`String(…)`, `Boolean(…)`, …). A For loop's current value is its index, an `Int32` in
  Elsa 4: it is kept for an `Int32`, `Int64` or `Decimal` input and refused for any other (Elsa 3 converted it into any input).
  A typed output, a typed variable, or a variable only Set Variable writes is not an untyped result. A loop value
  captured into a variable and read outside its loop keeps its own refusal. The same producer-kind checks apply to
  a `Variable` expression that reads the captured variable.
- **JavaScript expressions on typed inputs.** Elsa 3 converted what an expression returned to the type of its boolean,
  string or number input, so `return getCount();` could fill a text input from a number. Elsa 4 takes only a value of the
  matching kind. Where the script shows another kind, or reads a variable or input that can hold any kind (type `Object`, a
  loop's current item), the converted script contains Elsa 3's conversion, written out as JavaScript. A value Elsa 3 could
  not convert fails the activity, as it did in Elsa 3. Where the kind does not show (`return getOrder().total;`), the
  script stays as it is, and Elsa 4 fails the activity when the value is of another kind: write the conversion yourself,
  for example `String(…)`. Liquid always gives text.
- **Literal lists.** A literal bound to a collection input whose text is a JSON array (`["Approved","Rejected"]`,
  `[200,404]`) converts to that JSON array, as Elsa 3 converted the text. Elsa 4 reads literal text for a collection
  as a comma-separated list, so the brackets and quotes would otherwise become part of the items.
- **HTTP response body.** Elsa 4's `WriteHttpResponse.Body` is a JSON value: text is sent as is, anything else as JSON,
  and an unset content type is inferred as Elsa 3 did (`text/plain` for text, `application/json` otherwise). Elsa 3
  `Content` therefore converts when it is a literal or a `String` variable, or when the content type is unset, blank or JSON.
  Elsa 3 matched its JSON writer by exact media type and sent any other value's type name as text: another spelling of
  a JSON type (letter case, a parameter, `+json`) converts with `ELS3-BEHAVIOUR-HTTP-RESPONSE-JSON-VARIANT`, because
  Elsa 4 sends the JSON. An object with a non-JSON or computed content type and binary content are
  `ELS3-ACTIVITY-VALUE-OUTSIDE-CONTRACT`; a script with a typed declaration is `VF-IMP-008` (above). A content type expression with
  a blank script is null, as in Elsa 3.
- **Log** (`Elsa.Log` of the Elsa 3 `Elsa.Logging` module, spec 1254) converts to Elsa 4's Log activity. Message,
  level, category and attributes carry over. A null level converts to `Trace`, which is what Elsa 3 ran with, and a
  null message is refused with `ELS3-ACTIVITY-NULL-UNCONVERTIBLE`, because Elsa 3 faults the step on it. Three things
  differ, and each is reported:
  - Elsa 3 queued the entry and a worker wrote it to the host's default sinks (`LoggingFramework` configuration), with
    the definition's id, version id and version. Elsa 4 writes it during the step to the host's own logging under the
    step's category, with the workflow instance id only. Every converted Log carries
    `ELS3-BEHAVIOUR-LOG-DESTINATION`, which says what to configure in the Elsa 4 host and how to keep a definition id.
  - Bound `Arguments` carry `ELS3-BEHAVIOUR-LOG-ARGUMENTS-BY-NAME`: for `Acme order {OrderId}` and `{ OrderId: 42 }`
    Elsa 3 wrote `Acme order [OrderId, 42]`, Elsa 4 writes `Acme order 42`.
  - Named sinks (`SinkNames` with a name, or an expression) are refused with `ELS3-ACTIVITY-REMOVED-INPUT-BOUND`: Elsa 4
    has no named sinks. The guidance says to clear Sinks in Elsa 3, give the step a category of its own and route that
    category in the Elsa 4 host's logging. No sinks, null or an empty list converts.
- **JavaScript** converts when Elsa 4 runs it the same, and is refused otherwise. See
  [Migrating Elsa 3 JavaScript](#migrating-elsa-3-javascript).
- **Reusable workflows** (collection import, `IsReusable`):
  - The body becomes a schema-2 graph.
  - `SetOutput` of a declared output becomes the graph's own Set Output of that output (spec 1244): the name matches
    case-insensitively, as in Elsa 3, and the declared output's exact name is written. An undeclared name is
    `ELS3-ACTIVITY-REUSABLE-UNDECLARED-OUTPUT`. `SetVariable` sets the reusable's own variable (scope `workflow`), and
    `Correlate` and `SetName` act on the calling workflow, as in Elsa 3.
  - Collection import wraps the body's root in a Sequence that starts with one visible Set Output of null per declared
    output whose type accepts null, so an output that only some paths set reads as null in the caller, as in Elsa 3 (a
    later Set Output replaces it). A root without a `Done` of its own (an If, a Switch) is wrapped even without such an
    output, since the caller gets `Done` when it ends (#6300). The boundary's `Done` then maps from that Sequence's
    completion. An output with no null (a Boolean) stays absent when unset.
  - `Complete` becomes the graph `Complete` activity, at any depth, with the outcome's reference key (`Done` →
    `done`, other names verbatim). `End` does the same with `done`, but only in the workflow's root flowchart: Elsa 3
    `End` ends only its enclosing flowchart, so elsewhere it is `ELS3-ACTIVITY-UNSUPPORTED-MODE`.
  - In a workflow that is not reusable, `Complete` becomes `finish` at any depth too: Elsa 3.6.3 passes its signal up
    through every container (a loop completes itself and passes it on) to the workflow, which ends, as `finish` does.
  - `Done` is always declared and mapped from the natural completion (of the wrapping Sequence when there is one).
  - Several literal outcomes (a JSON list, literal or `Object`) become the graph `Complete`'s literal `outcomes` list of
    reference keys, so the caller follows every one of them (spec 1208 FR-029); one outcome stays `outcome`. Several
    outcomes in a workflow that is not reusable (Elsa 4 `finish` names one) are `ELS3-ACTIVITY-UNSUPPORTED-MODE`. An
    undeclared outcome is declared with a warning; a declared outcome nothing reaches is dropped with a warning.
  - A JavaScript outcome (spec 1248) carries over to the graph `Complete`'s `computedOutcome`, converted as every
    script is. It may name any declared outcome, so the activity declares exactly the declared outcomes plus `Done`
    and none is dropped as unreached. At run time `null` is `Done`, a string is one outcome and a list of strings
    several, each matched exactly; a name the workflow does not declare faults the activity, and any other value (a
    number, an object, `""`, `[]`) faults the Complete. Elsa 3 silently followed nothing for an unknown name and
    turned other values into `Done`. In a workflow that is not reusable, a Complete's JavaScript outcome (at any depth)
    becomes `finish`'s outcome expression: any non-empty name (or a one-element list of one) finishes the workflow, `null` is `Done`, and any other
    value stops the run at an incident naming the node and the value. An outcome expression in another language stays
    `ELS3-ACTIVITY-UNSUPPORTED-MODE`.
- **Flowcharts** (spec 239) become Elsa 4 Flowcharts with their connections:
  - A connection keeps its source, target and port. The port is mapped by the map's outcome rules (an Elsa 3 `If` or
    `Switch` completes with `Done`; Elsa 4's completes with `True`/`False` or a case match, so one connection becomes
    one per Elsa 4 outcome), or kept when the Elsa 4 activity emits it. Target ports and vertices have no behaviour and
    are dropped.
  - A RunJavaScript `Done` connection stays on `Done`, with or without possible outcomes (spec 1208, #3295).
  - A Switch or FlowSwitch in `MatchFirst` mode (the default) gets a synthesized `Value` that returns the first true
    case's label. In `MatchAny` mode (`MatchAny`, `matchAny` or `1`) it becomes the Elsa 4 Switch's `MatchAny` mode,
    each case keeping its own condition (read with JavaScript truthiness, as in `MatchFirst`), so every true case's
    connection runs, or `Default` when none is true (spec 1208 FR-028). In either mode a case condition may be a
    script body, as Elsa 3 ran it: several statements that end with a top-level `return` or with the value itself
    (#6318); one that ends with any other statement stays refused. S-12 also recursively converts structured
    MatchAny case activities, waiting for every selected body before completion. Empty selected cases suppress Default.
    A newly enabled body-containing MatchAny Switch refuses owning labels `Break`/`Done` and effective or unproven
    native Break escaping a body with localized `ELS3-ACTIVITY-UNSUPPORTED-MODE` guidance. Rename control labels or
    restructure the body. Safe unused declared ports and supported case-local consuming loops remain convertible;
    a script-selected Break can change internal container behavior even if an outer container consumes it. A
    JavaScript mode (spec 1246) keeps the one Switch, runs it as `MatchAny`, and gives each case a condition that reads
    the mode, then every case condition, in Elsa 3's order: under MatchAny (`MatchAny`, `1`, `'1'`) its own condition
    decides; under MatchFirst (`MatchFirst`, `0`, `'0'`, `null`, `undefined`) a case is taken only when it is the first
    whose condition holds. Names are trimmed and read case-insensitively (Elsa 3 was case-sensitive); any other value
    faults the switch before a case condition runs. With no cases the mode is not evaluated (warned). Case ids and
    bodies stay; `ELS3-BEHAVIOUR-SWITCH-MODE-AT-RUN-TIME` records that the mode and conditions are read once per case. Other expression languages, JavaScript that does not parse or
    ends with a statement rather than its value, and unknown literal modes remain refused. A newly enabled body also refuses invalid Done co-selections and
    unproven native-completion flow through helper aliases, eval/Function compilation, prototype constructors or
    unresolved computed prototype/callable access. Numeric literal indexes, named data properties, protected variable
    reads and proved ordinary scripts remain eligible. These scoped proof limits do not change standalone modes.
    Every case carries a stable identity.
    A SendHttpRequest with expected status codes has no `Done` in Elsa 4, so its `Done` connection becomes one per
    code and one for the unmatched status code: Elsa 3 fired `Done` with every response, but not on "Failed to
    connect" or "Timeout" (`FlowSendHttpRequest`). The non-flow `SendHttpRequest` completed with `Done` after every
    result, so its `Done` connection becomes one from `Done`, `Failed` and `Timeout` to the same target (#6341).
  - `startNodeId` is always set: a `Start` activity's target, else the first start-capable child, else the first child
    with no inbound connection (a connection removed as dead still counts, as in Elsa 3), else the first child.
  - `FlowFork`, `FlowJoin` and `Start` leave no node: a fork becomes several connections on one port (fan-out), a join
    becomes the implicit join of what follows it, `Start` becomes the start node. A first-wins join over waiting
    branches is the exception: a `Parallel` takes its place.
  - Joins: an implicit join and `WaitAllActive` convert. `WaitAny` converts when its branches cannot run at the same
    time. When they can, they must start at one point and lead straight to the join. If each waits for something on the
    way (an event, a delay) and the workflow starts before them, they become a `Parallel` with a threshold of one, which
    cancels the others. If each is one
    activity that never waits, Elsa 3 ran them all before the join, so they become an implicit join. `WaitAll` converts
    when every branch provably runs. Otherwise `ELS3-ACTIVITY-GRAPH-JOIN-UNSUPPORTED`.
  - A loop converts wherever it starts, also with several ways back and inside another loop. Refused with
    `ELS3-ACTIVITY-GRAPH-LOOP-UNSUPPORTED`: a join in or behind the loop that a path reaches without passing the loop's
    first activity (Elsa 3 did not run that join after the first pass), two ways back to one activity that one
    completion follows together (Elsa 3 ran it twice), and a way back into a fork or join that does not lead to exactly
    one activity.
  - Other refusals: `ELS3-ACTIVITY-GRAPH-DUPLICATE-NODE-ID` (two activities of a flowchart share an id),
    `ELS3-ACTIVITY-GRAPH-CONNECTION-INVALID` (unknown node, or connections on a non-flowchart),
    `ELS3-ACTIVITY-GRAPH-OUTCOME-UNMAPPED` (a port the Elsa 4 activity does not emit, or a case-variant port into a
    WaitAll or expression-mode join, which dropping would let run), `ELS3-ACTIVITY-GRAPH-START-AMBIGUOUS`
    (a `Start` or fork at the start that leads to several nodes).
  - A connection Elsa 3 never follows (leaving `Complete`, `End` or `Break`, a fork port outside its branches, or a port that
    differs only in letter case from an outcome Elsa 3's activity completed with, `Done` by default: Elsa 3
    matched ports ordinally) is removed with `ELS3-BEHAVIOUR-DEAD-CONNECTION-REMOVED`.
  - Several start triggers stay in one flowchart. Elsa 4 starts a run at the trigger that fired (spec 238). A start
    trigger that another activity leads into, and that is not the start node, is
    `ELS3-ACTIVITY-GRAPH-START-TRIGGER-MISPLACED`: Elsa 4 cannot begin a run there.
- **Imported reusable activities are published after the import commits** (spec 246). The commit writes each new
  activity definition with no head and the draft of its first selected version; the import's publish phase then
  publishes every selected version through the activity publisher under the plan's version id, dependencies first and
  the versions of one definition in ascending order. The apply, a replay and a status read report each version's
  publication state; a version the publisher refuses blocks only the versions that use it, and a later apply of the
  same export (a new idempotency key) publishes what is still missing. Publishing needs the
  `Elsa3ImportActivitiesPublishing` feature; without it, an apply that selects a reusable workflow is refused with
  `ELS3-REUSABLE-PUBLISHING-UNAVAILABLE`.
  - Conversion runs the selected reusable versions in that publish order, so a caller routes on the outcomes the
    target's own conversion declares (its published contract).
  - A reusable body's natural completion maps from its root's own `Done` key to the boundary's `done`.
  - Refused until Elsa 4 graph activities support them: a reusable whose body starts from a trigger
    (`ELS3-REUSABLE-UNSUPPORTED-START-TRIGGER`; 'Can start workflow' on a non-trigger only picks the start node and is fine), uses Finish, which in Elsa 3 ends the whole calling workflow
    (`ELS3-ACTIVITY-REUSABLE-FINISH-UNSUPPORTED`, an Elsa 4 behaviour; its guidance says how to restructure).
  - A reusable body that reads its inputs, its variables or another activity's result, or captures an output into
    one of its variables, converts as a workflow body does: an Elsa 4 graph activity is a closed scope whose request
    is its own inputs and whose root variables are its own (spec 265, #3027).
  - What to change in Elsa 3 before exporting: [Elsa 3 migration readiness](../../../../docs/reference/elsa3-migration-readiness.md).
  - To test-migrate a whole export and get a redacted report and a `migrated/` folder, run the migration CLI:
    [Elsa 3 workflows migration tooling](../Migration/Tooling/README.md).

- **BulkDispatchWorkflows** (spec 1242). It becomes the Elsa 4 structural activity `BulkDispatchWorkflows` with the
  same `Items` and branches. The conversion generates its `Dispatch` slot child, a `DispatchWorkflow` with id
  `{elsa3NodeId}.dispatch`, from the Elsa 3 dispatch members:
  - `WorkflowDefinitionId` is a literal (pinned at publish) or an expression (see the point on an expression below); `StartNewTrace` and `ChannelName` must be unset,
    false or empty (`ELS3-ACTIVITY-REMOVED-INPUT-BOUND`). A bulk dispatch that waits, or whose wait is an expression, gets
    `ELS3-BEHAVIOUR-WAITED-CHILD-CANCELLED-WITH-PARENT`: Elsa 4 cancels a waited child with its caller, where Elsa 3
    left it running.
  - `WaitForCompletion` goes to the Dispatch node: missing is `true` (Elsa 3's default), null or a valueless literal is
    `false`, a literal is read in any letter case, an expression is carried and now evaluated once per item.
  - `CorrelationIdFunction` becomes the Dispatch node's `CorrelationId`. `get{DefaultItemInputKey}()` (for example
    `getItem()`) and `args.<camelKey>` read the item as the bulk node's `variables.currentItem`; a workflow input or
    variable named like the accessor still wins, as in Elsa 3.
  - `Inputs` is generated per item: the literal `Input` map's entries, then a map item's members that the target
    declares (matched in any letter case, passed in the declared spelling), or any other item under the item key when
    the target declares it. The item wins a clash. `ParentInstanceId` is not passed. The target's declared inputs come
    from the same import or from a workflow already published in Elsa 4 (read by the reusable-activity materializer
    from the newest live published executable of the import's tenant or of no tenant, when the host registers the runtime's executable and source-reference
    stores; a Design-only host knows same-import targets only); a target in neither is
    `ELS3-ACTIVITY-BULK-DISPATCH-TARGET-UNKNOWN`. A target declaring two inputs that differ only in letter case is
    `ELS3-LITERAL-KEY-AMBIGUOUS`. A literal `Items`, an expression or blank `DefaultItemInputKey` and an
    expression `Input` are `ELS3-ACTIVITY-VALUE-OUTSIDE-CONTRACT`.
  - **A `WorkflowDefinitionId` given by an expression** (spec 1255 FR-021) is carried to the Dispatch node, with
    warnings `ELS3-BEHAVIOUR-DISPATCH-TARGET-COMPUTED` and `ELS3-BEHAVIOUR-BULK-DISPATCH-TARGET-COMPUTED`. The
    conversion cannot read the inputs the chosen workflow declares, so `Inputs` is the literal `Input` map's entries,
    unchecked, and then every member of a map item under its own name, or any other item under the item key. What
    differs from Elsa 3: a member the chosen workflow does not declare, or spells in another letter case, faults that
    item's dispatch; an item that is not a map faults it when the workflow does not declare the item key; and the
    expression is evaluated for each item. To make the conversion exact, make `Items` give objects that carry exactly
    the declared inputs: `return getAcmeOrders().map(order => ({ OrderId: order.orderId }));`.
  - With a literal-false wait `Completed` is never emitted, and it is dropped with
    `ELS3-BEHAVIOUR-DEAD-CONNECTION-REMOVED`, as is `Canceled` (never emitted), also where `Done` reaches the same
    target. Otherwise `Completed` is dropped silently where `Done` already reaches its target (not a WaitAll join). Any other route, and any
    connection Elsa 3 never followed into a WaitAll join, is `ELS3-ACTIVITY-BULK-DISPATCH-OUTCOME-ROUTE`: connect the follow-up to `Done`. With a literal-false
    wait the branches never ran in Elsa 3 and are dropped with the same warning.
  - A branch reading what Elsa 3 passed it about the child (`ChildInstanceId`, `WorkflowOutput`, `WorkflowInstanceId`,
    `WorkflowStatus`, `WorkflowSubStatus`) is `ELS3-ACTIVITY-BULK-DISPATCH-CHILD-RESULT-READ`.
  - Every conversion warns `ELS3-BEHAVIOUR-BULK-DISPATCH-CAPPED` (more than 1,000 items fault; at most 16 passes open at
    once; batch with a sequential ForEach) and `ELS3-BEHAVIOUR-BULK-DISPATCH-ITEM-INPUTS` (only declared inputs, no
    `ParentInstanceId`, `ChildFaulted` also for cancelled and undispatchable children, an inherited correlation id
    without a function, a per-item wait).
  - Outer writes: Elsa 3 ran the branches one at a time, Elsa 4 runs them concurrently. A branch that writes a variable
    declared outside the bulk node (a Set Variable, a captured output or a script) converts with
    `ELS3-BEHAVIOUR-BULK-DISPATCH-OUTER-WRITE`, and publish adds Elsa 4's `ValueFlow/ConcurrentWrite` warning. Record
    per-child results in the child workflow, or compute the total after the bulk dispatch.
  - Elsa 3 silently dispatched nothing for an `Items` value that is not a collection; Elsa 4 faults, as ForEach does.
- **ParallelForEach** (#5832) becomes the Elsa 4 activity of that name.
  - Every conversion warns `ELS3-BEHAVIOUR-PARALLEL-FOREACH-BOUNDED`: more than 1,000 items fault, and at most 16 passes
    run at once. One without a body warns `ELS3-BEHAVIOUR-PARALLEL-FOREACH-NO-BODY`, because Elsa 3 never completed it.
  - An `Items` that is a value and not an expression is refused: Elsa 3 read it as text and ran no pass. An expression
    that returns something else than a list converts; Elsa 3 ran no pass for it, Elsa 4 faults, as ForEach does.
  - A Break in the body ends its own pass, where Elsa 3 also left the loop around the ParallelForEach
    (`ELS3-BEHAVIOUR-BREAK-STOPS-AT-PARALLEL`).

## A reusable workflow that is also started by its id

Elsa 3 could start a workflow that is usable as an activity: Dispatch Workflow, Execute Workflow and Bulk Dispatch
Workflows took its definition id. In Elsa 4 those activities start workflows only, and a reusable workflow imports as an
activity, so a caller that names one by a literal id is refused with `ELS3-REUSABLE-DISPATCH-TARGET-IS-ACTIVITY`. A
caller that computes the id converts, and fails at run time when no workflow has that id; it never starts an activity.

To keep both uses, name the reusable's Elsa 3 definition id when you import (#6850). Nothing is created without being asked for:

| Import | Setting |
|---|---|
| Migration tool | `--also-as-workflow <id>`, repeated per id |
| At engine start (`Elsa3JsonReconciliation`) | `"AlsoAsWorkflow": ["<id>"]` |
| Upload | query parameter `alsoAsWorkflow=<id>`, repeated per id |

An id the export has no reusable workflow for refuses the import (`ELS3-REUSABLE-ALSO-AS-WORKFLOW-UNKNOWN`); at engine
start it is a warning in the log, so that a file can be taken away after its import.

The named reusable then imports twice: as its activity, as always, and as an ordinary workflow whose definition id is the
old Elsa 3 one, so callers find it unchanged. You can see, change and publish that workflow like any other:

- **Steps.** One step runs the activity, then a Set Output per output.
- **Inputs and outputs.** The workflow has the reusable's inputs and outputs, by name. An output the reusable did not
  set is null for the caller; Elsa 3 left it out.
- **Outcome.** The workflow completes whatever outcome the activity ends with, and a caller that waits follows Done.
- **Identity.** A started run has its own instance, name and correlation id. What the activity sets on them stays on
  that run, not on the caller.
- **Strategies.** The reusable's incident, activation and commit strategies convert onto the workflow, because Elsa 3
  applied them to a run started by its id, though the activation strategy not to one that another workflow dispatched.
  Elsa 4 limits those runs too. The activity still ignores all three. A strategy that does not convert, such as a custom
  one, refuses the reusable as it does any workflow; without the request, its activity imports.
- **Version.** Each imported Elsa 3 version gives a workflow version that runs exactly that version of the activity.
  Importing the same export again reuses it. A newer Elsa 3 version becomes the workflow's next version; publishing a
  newer activity version alone does not change the workflow. When the newest version is refused, an older version that
  was a regular workflow does not take its place.

## Migrating Elsa 3 JavaScript

Elsa 4 evaluates JavaScript in a sandbox. Each expression sees the parameters it declares (`args`) and the workflow
variables it reads by name (`variables`, spec 1222). It has the native `Date`, `Temporal`, `Intl` and `Math` (including
`Math.random`) on the host clock, in UTC with the invariant culture, and the built-in functions of spec 1223 and `deepClone` (#6215); its values
are JSON, so no live .NET object reaches a script. The converter therefore converts an Elsa 3 construct only when Elsa 4
gives the same result. Anything else refuses the whole definition with a stable code. The guidance in each refusal says
what to change in the Elsa 3 workflow so that it converts. Specs 236, 247 and 1223 hold the details (spec 247:
[JavaScript conversion](https://github.com/elsa-workflows/elsa-foundation/blob/2e9945791/specs/247-elsa3-js-host-functions/contracts/javascript-conversion.md); spec 1223:
[conversion and diagnostics](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/1223-expression-capabilities/contracts/conversion-and-diagnostics.md)).

**Date interpretation.** Elsa 3 evaluated script dates in its server's time zone and culture. The `Elsa3Mapping` feature's
`DateInterpretation` setting says how the converter reads Elsa 3 local time (spec 1223 FR-034): `Refuse` (the default)
refuses zone-dependent date usage with guidance; `AssumeUtc` converts it as UTC with the warning
`ELS3-BEHAVIOUR-DATE-ASSUMED-UTC` on each affected expression; `SourceTimeZone`, with `SourceTimeZone` set to the Elsa 3
server's IANA zone (for example `Europe/Amsterdam`), rewrites each zone-dependent call into explicit `Temporal` code in
that zone through one helper written into the converted expression. Every expression still evaluates in UTC. A
workflow whose scripts the setting decided gets the info `ELS3-DATE-INTERPRETATION`.

### What converts

| Elsa 3 | Elsa 4 |
|---|---|
| `getVariable("x")`, `variables.x`, `variables["x"]` in an input expression or a RunJavaScript body | `variables.x`, spelled as the variable is declared; publish pins it to the nearest declaring scope. A loop's own `CurrentValue` becomes `variables.currentItem` or `variables.index` |
| `getVariable("CurrentValue")`, `getVariable("CurrentIndex")` (also `variables.…`, `getCurrentValue()`) in a For, ForEach or ParallelForEach body | Elsa 3 declared these per-pass variables on the body (ForEach and ParallelForEach: both; For: `CurrentValue` only), ahead of any workflow variable of that name. The nearest enclosing loop that declares the name owns the read: ForEach and ParallelForEach `CurrentValue` → `variables.currentItem`, `CurrentIndex` → `variables.currentIndex`; For `CurrentValue` → `variables.index`, pinned to the loop node. The conversion follows where Elsa 3 stored the pass's variable (in the body when it is a Sequence, Flowchart or Parallel, else in the nearest enclosing one, after that container's own variables) and binds to the loop only where Elsa 3 read the pass value on every run. A variable of that name that Elsa 3 found first on every run (one of a container nested inside the body) keeps today's handling, unless an inner loop declaring the name or an id clash (below) applies. A read Elsa 3 resolved differently from run to run is refused (`VF-IMP-002`): a variable further up that hides the pass from a JavaScript lookup only until the workflow suspends (Liquid, and JavaScript after a resume, read the pass value); an inner loop declaring the name that may run before the read (not for a read ahead of it in the body's sequence or flowchart, nor in its own inputs when nothing in its body may suspend: Elsa 3 evaluates them again on a resume), or (where the read would reach the pass value) a reusable activity anywhere in the body (it runs inline and may hold such a loop), a loop or reusable activity that may run alongside and overwrite it, an earlier loop's leftover variable that changes the outcome (also for a read outside any loop, where a loop whose body is no container may have run before it), a declared variable with the per-pass variable's Elsa 3 id (`currentValueVariable`), or, in a reusable workflow, a variable that a calling loop's pass held above it may sit behind. Known limit: a reusable workflow is converted without its callers, so a caller that runs it inside its own loop with a container variable of the same name between the two still reads that variable in Elsa 3; the converted read binds to the reusable's loop. A generated `get{Name}()` reads the variable Elsa 3 registered it for last: per-pass variables after a scope's own, and the workflow's variables after all. A write to them is refused, as for any loop value (#5873). A ParallelForEach started every pass before the first one went on, so passes that share one Elsa 3 variable left the last item in it: a read below a body that is no container, in a ParallelForEach inside another loop, or after a loop that may have left its variable behind, is refused too (#5832). Known limit: a reusable workflow with a ParallelForEach that a caller runs inside its own loop shared the caller's variable in the same way; its converted reads give each pass its own item |
| `getVariable(name)`, `variables[name]` (a computed name) in an input expression or a RunJavaScript body | Kept as written; the Elsa 4 run-time lookup resolves the name nearest scope first and records the read. Inside a loop where no per-pass variable is in reach, or where a name is declared in more than one visible scope, the conversion warns (`VF-IMP-011`). Inside a For or ForEach body, or after a loop that left its last pass behind (a body that is no container), where the name could reach the loop's per-pass `CurrentValue`/`CurrentIndex`, which that lookup does not know, it is refused (`ELS3-ACTIVITY-VALUE-OUTSIDE-CONTRACT`) with guidance to use a literal name (#5873) |
| `getInput("x")`, and a body's other reads (inputs, activity results, metadata) | A declared parameter, read as `args.x`. A body's variable reads are not arguments: it reads them over its variable session (spec 1222 FR-026a, FR-033) |
| `{{ Variables.x }}` in Liquid | `{{ variables.x }}` |
| `get{Name}()` generated for a variable (`get` + the name with its first letter upper-cased) or a workflow input (`get` + the name as written) | The same read as `getVariable`/`getInput`. Elsa 3's precedence applies: an activity output accessor `get{Output}From{Activity}()` shadows both and is refused; an input shadows a variable with the identical accessor name. In a reusable workflow, Elsa 3 declared inputs as variables, so only the variable-style name exists |
| A read or write by name of a variable that an enclosing Sequence, Flowchart or Parallel declares: `getOrder()`, `setOrder(…)`, `getVariable('Order')`, `variables.Order`, `{{ Variables.Order }}` | `variables.Order`, bound to the nearest container that declares the name, and to the workflow's variable where none does, as Elsa 3 looked it up (#6321) |
| `getCorrelationId()`, `getWorkflowInstanceId()` | A `WorkflowInstance` parameter that reads the running instance's correlation ID (null when it has none) or instance ID |
| `isNullOrEmpty(x)`, `isNullOrWhiteSpace(x)` | An inline function with .NET's semantics, including .NET's whitespace characters |
| `newGuid()`, `newGuidString()`, `getGuidString()`, `newShortGuid()`, `getShortGuid()`, `parseGuid(s)` | The Elsa 4 built-ins of the same name, which return Elsa 3's text as a string: the canonical 36-character form, or Elsa 3's short form (Base64 of the GUID's bytes without `/`, `+`, `=`). A GUID used as text (`'id-' + newGuid()`, `newGuid().toString()`) gives the same text. `toString('N')` and the other .NET formats convert too, also through a local or a parameter that holds nothing but GUIDs (#6411); a GUID the converter cannot follow is refused with `VF-IMP-012`, or `VF-IMP-005` for one from `Guid.NewGuid()` or `Guid.Parse` |
| `stringToBase64(s)`, `stringFromBase64(s)` | The Elsa 4 built-ins of the same name: UTF-8 text and standard Base64, as in Elsa 3 |
| `bytesToString(b)`, `bytesFromString(s)`, `bytesToBase64(b)`, `bytesFromBase64(s)` | The Elsa 4 built-ins of the same name, on `Uint8Array`s, as in Elsa 3 (spec 1247). Bytes cannot leave the script: a returned or stored byte array fails the run |
| `streamToBytes(f.openReadStream())`, `streamToBase64(f.openReadStream())` | `fileToBytes(f)`, `bytesToBase64(fileToBytes(f))` (spec 1247), whatever `f` is: only an uploaded file had `openReadStream()` in an Elsa 3 script, and `fileToBytes` fails naming itself when `f` is no file |
| `file.name`, `file.fileName`, `file.contentType`, `file.length` on an uploaded file | Unchanged: the members of an Elsa 4 `File` |
| A custom function `getSettings(…)` with a registered host function of the same name after its namespace prefix (`new JavaScriptHostFunctionDeclaration("acme.getSettings", …)`) | A call to that host function, `acme.getSettings(…)`, with its arguments converted as written. Elsa 4 host functions carry a namespace prefix (ADR 0045 §5 D-5); the migration plan records which prefix each function gets. No mapping is declared: the name after the prefix is the match. A name the converter converts itself (`toJson`, `getVariable`, `isNullOrEmpty`, the Elsa 3 functions that are Elsa 4 built-ins, such as `newGuid`; `deepClone`, which Elsa 3 did not have, is matched like any custom function), the setters (`setVariable`, `setOutput`, …), `getOutputFrom`, the outcome setters and instance-state helpers (`setOutcome`, `setCorrelationId`, `getWorkflowInstanceName`, …), the read roots (`variables`, `input`, `activities`, `workflow`, `args`), the CLR, lodash and moment globals, or a standard JavaScript global (`String`, `encodeURIComponent`, …) is never matched. Two namespaces carrying one name, a variable, input or activity output whose generated accessor has the same name, or a script that declares the namespace root are refused as ambiguous (`VF-IMP-002`) |
| `toJson(x)` | `JSON.stringify(x)`, with the warning `ELS3-BEHAVIOUR-TOJSON-STRINGIFY`: Elsa 3 escaped `<`, `>`, `&`, `'`, `+`, `` ` `` and characters outside the Basic Multilingual Plane, trimmed a `Date`'s fractional seconds, wrote `undefined` as `null` and failed on `NaN`. Elsa 4 has no `toJson` |
| `Math.random()` | Native `Math.random()` |
| `Date.now()`, `new Date()` as an instant, `getTime()`, epoch arithmetic, `new Date(number)`, `Date.UTC(…)`, `toISOString()`, the `getUTC*`/`setUTC*` methods, parsing text with `Z` or an offset, parsing a date-only text | Native `Date` on the host clock, under every date interpretation |
| A read of a `DateTime` or `DateTimeOffset` variable or input | A `Date` of the same instant (`v == null ? v : new Date(v)`), because Elsa 3 handed scripts a `Date` and Elsa 4 hands over ISO 8601 text |
| Local date and time: `getHours()` and the other local getters and setters, `new Date(y, m, …)`, parsing text without an offset, parsing a value that is not a literal | Under `AssumeUtc`: as written, in UTC, with a warning. Under `SourceTimeZone`: rewritten into `Temporal` code in the server's zone, with `Date`'s roll-over of out-of-range fields and its handling of skipped and repeated hours. Refused under `Refuse` (below) |
| `toLocaleString(locale)`, `localeCompare(other, locale)`, an `Intl` constructor with a locale | As written. On a date, the text also needs an explicit `timeZone` (below) |
| A top-level `return` | The body runs as a function. A trailing expression gets a `return`; a bare `return;` produces no value, normalized only by the pinned `UndefinedAsNull` policy |
| A statement-form expression | A function that returns its last expression |
| A RunJavaScript body | Reads go through the `arguments` input, and the completion value becomes a `return`. A body whose last line is a `//` comment ends with a newline, so the comment cannot break Elsa 4's script wrapper (#3171) |
| An expression whose value is `undefined` (a missing property, a function that returns nothing) | The pinned `UndefinedAsNull` policy gives null when the converter option is enabled; otherwise the native boundary refuses consumed undefined. Expression source is not rewritten with `?? null`. A bound RunJavaScript result uses the same explicit boundary. |
| `setVariable('x', v)`, a generated `setX(v)` in a RunJavaScript body (a workflow's, or a reusable workflow's since spec 1241) | `variables.x = v` (`variables["x"] = v` when the name is not an identifier), a whole assignment written with the step (spec 1231 FR-032, Q6). Where the call's value could be read (the script's last statement, or inside an expression) it becomes `void (variables.x = v)`, since Elsa 3's setters returned nothing |
| `setVariable(name, v)` with a computed name in a RunJavaScript body (a workflow's, or a reusable workflow's since spec 1241) | `variables[name] = v`: the name resolves when the script runs, nearest scope first; an undeclared name faults the step, where Elsa 3 created the variable (spec 1231 FR-033 as amended, #4899). A Run JavaScript body gets no import check of which names it can reach, as for a computed read in a body, except inside a For or ForEach body, or after a loop whose body is no container left its last pass behind, where it is refused like a computed read (#5873) |
| `getVariable('x').m = v`, `getX().m++`, `variables.x.m = v` in a RunJavaScript body (a workflow's, or a reusable workflow's since spec 1241) | The same member change through `variables.x`: written as the stored value with that change (ADR 0090 C2, C3) |
| `setOutcome(…)`, `setOutcomes(…)` in a RunJavaScript body | The body returns `complete(<value>, <pending selection>)` (spec 1208). Each call replaces the pending selection, and a body that sets nothing completes with `Done`. Literal names join the possible outcomes. A computed name, when the activity lists possible outcomes, selects any name outside them as a converter-declared outcome "Unlisted outcome" with no connection, so that path ends as in Elsa 3 (info `ELS3-SCRIPT-OUTCOME-CATCHALL`) |

### What is refused, and what to change in Elsa 3

| Elsa 3 construct | Code | Change in the Elsa 3 workflow |
|---|---|---|
| `Guid`, `Random`, `crypto.randomUUID()` | `VF-IMP-005` | Use `newGuid()` for a GUID, or `Math.random()` for a random number |
| `DateTime`, `DateTimeOffset`, `TimeSpan` | `VF-IMP-005` | Use JavaScript's `Date` or `Temporal` |
| A CLR namespace (`System.…`, `Microsoft.…`) or `importNamespace(…)`, which Elsa 3 provided when CLR access was on | `VF-IMP-012` | Rewrite it with JavaScript or a built-in function, or move the .NET call into an activity. It is .NET usage, never a component to build |
| Local date and time (see above) under the date interpretation `Refuse` | `VF-IMP-005` | Set the converter's date interpretation to `SourceTimeZone` with the Elsa 3 server's IANA zone, or to `AssumeUtc`; or use UTC methods or an explicit offset |
| Local text on a date: `toString()`, `toDateString()`, `toTimeString()`, `Date()`, `toLocaleString(locale)` or `Intl.DateTimeFormat(locale)` without a `timeZone`, under `Refuse` or `SourceTimeZone` | `VF-IMP-005` | Use `toISOString()`, or pass an explicit `timeZone` and locale. Elsa 3's local text depended on the server's operating system. Under `AssumeUtc` it converts with a warning |
| `toLocaleString()`, `toLocaleDateString()`, `toLocaleTimeString()`, `localeCompare` or an `Intl` constructor without an explicit locale | `VF-IMP-005` | Pass an explicit locale (for example `'nl-NL'`). Elsa 3 used the server's culture; Elsa 4 uses the invariant culture |
| A member of a value that was a live .NET object in Elsa 3: the result of `newGuid()` or `parseGuid()` (other than `toString()`), a variable or input of a wrapped .NET type (`TimeSpan`, `Uri`, …), a .NET member of a list or dictionary (`Add`), or such a value passed to `toJson`; a .NET type (`new Uri(s)`, `Enumerable.Range(…)`); a PascalCase method on a value the script did not define (`items.Where(f)`) | `VF-IMP-012` | Rewrite it with JavaScript (the string and array methods, `Date`, `Intl`, `JSON`) or a built-in function. Elsa 4 values are JSON. The same check runs at publish (`Scripts/DotNetMemberUsage`). The refusal still lists the script's other custom globals (`ELS3-JS-HOST-FUNCTION-MISSING`), except a name the check flagged as .NET: a constructed type (`Uri` in `new Uri(s)`) or the root of a flagged member (`lib` in `lib.Format(1)`). The check also runs when the expression is refused on another ground, so a .NET type next to another refusal is reported as `VF-IMP-012`, never as a component; there it reads the Elsa 3 source when the conversion stopped before producing one, and a use whose value comes from a name already refused on another ground (an Elsa 3 global Elsa 4 does not have, such as `DateTime`, `Guid` or `Random`, or a host function refused where no host function can take it over, such as `moment`), through calls, constructions, member reads and locals (`new Random(1).Next()`, `const r = new Random(); r.Next()`, `moment().Format()`), is not refused twice. A listed component is no such refusal: a .NET-style use of its result (`lookup(1).Format()`, `var c = getCustomer(); c.Name.ToUpper()`) is `VF-IMP-012` next to the component, on every path alike and whatever else the script does, because a host function that takes the component over returns JSON too. Sloppy-only syntax (a legacy octal `010`, refused itself) does not change the result: the check then reads the source as the sloppy script Elsa 3 parsed. A custom library Elsa 3 exposed as a .NET object with PascalCase members (`myLib.Format(1)`) is refused here as .NET usage, not as a component |
| A way to a variable, input or output that the converter does not see (#6433): `globalThis`; `this.getOrder()` in a function; `getVariable`, `setVariable` or a generated `getOrder` or `setOrder` used as a value (`const read = getOrder`, `names.map(getVariable)`); a top-level `var` with the name of one of them | `VF-IMP-006` | Name the variable directly, call the function where it is used, and give the script's own value another name. A name the script itself declares in a function, or a member it defines itself, converts |
| Code built when the script runs (#6433): `eval`, `Function`, or a `constructor` member that is called, stored or passed on, also when its name is built from fixed text (`x['con' + 'structor']`) | `VF-IMP-005` | Write the code itself in the script. Looking at a type converts (`x.constructor === Array`, `x.constructor.name`, `f instanceof Function`) |
| `setOutcome(…)`, `setOutcomes(…)` in an input expression | `VF-IMP-005` | Move the call into a RunJavaScript, or route with a Decision or Switch activity. Only a RunJavaScript script selects outcomes in Elsa 4 |
| `setOutcome(…)`, `setOutcomes(…)` with a computed name in a RunJavaScript whose possible outcomes are empty | `VF-IMP-005` | List every outcome the script can set in the activity's possible outcomes |
| A RunJavaScript body that calls `setOutcome` and declares its own `complete` | `VF-IMP-005` | Rename the script's `complete`. Elsa 4 reserves it for the returned completion form |
| `streamToBytes(x)` or `streamToBase64(x)` where `x` is not `<expression>.openReadStream()` | `ELS3-JS-HOST-FUNCTION-MISSING` (`ComponentName`: the function) | Read an uploaded file's bytes as `streamToBytes(file.openReadStream())`, or move the conversion into an activity. Elsa 4 scripts have no streams. A host that rebuilt one of them registers it under the same name with a namespace prefix, and the call converts instead |
| `openReadStream()` used any other way (`const s = f.openReadStream()`), or another member of an uploaded file (`headers`, `copyTo(…)`) | `VF-IMP-012` | Read the bytes as `streamToBytes(file.openReadStream())`, and only `name`, `fileName`, `contentType` and `length` otherwise (spec 1247) |
| A custom function a host function replaces (same name after the prefix), used other than in a direct call: `const f = getSettings`, `items.map(getSettings)`, `o.fn = getSettings` | `ELS3-REPLACED-FUNCTION-REFERENCE` | Call it directly, for example `items.map(item => getSettings(item))`. The converter rewrites only direct calls |
| An undeclared global no host function replaces, used as an object or a value: `items.map(lookupCustomer)`, `const f = lookupCustomer`, `settings.region`, `myLib.format(1)`, `lookupCustomer.call(…)`, `new Lib()` | `ELS3-JS-HOST-FUNCTION-MISSING` (`ComponentName`: the name) | It was a custom Elsa 3 global. A host function registered as `<prefix>.<name>` replaces only direct calls `<name>(…)`, so the guidance promises no rewrite. Used as a value (`items.map(f)`, `f.call(…)`, a tagged template): call it directly, or compute the value with plain JavaScript or in an activity. Used as an object (a member root `myLib.format(1)`, or a `new` target): Elsa 4 host functions are functions, not objects, so register each member the workflow needs as its own prefixed host function (`acme.myLibFormat`) and call it directly in the Elsa 3 workflow, or compute the value otherwise. A refused Elsa 3 built-in read as a value (`const g = getConfig`) gets that built-in's own guidance. A `delete` operand is no read and is not reported (the strict-mode parse refuses it). Each name is reported once per expression, across calls and other uses, with the guidance of its most specific use (a direct call's if any use is one, else an object use's), also next to the expression's other refusals, for the arguments of a call or construction refused on any ground (`foo(bar())`, `getConfig(myFn())`, `toJson(myFn(1), 2)`, `new DateTime(myFn(1))`, `crypto.randomUUID(myFn(1))`), and for the assigned value and computed key of a refused ambient write (`variables.x = myFn(1)`, `variables[myFn(1)] = 2`). A `get{Name}()` no variable or input has is no ambient value: a change of a member of its result (`getCustomer().name = 'x'`, `getCustomer().count++`) lists `getCustomer` as a component and is not refused as an ambient write; a standard JavaScript global, a read root, Elsa 4's `complete`, a name the script writes itself before every use in source order (refused as an undeclared write; a use before the first write, or in the right side of the assignment that writes it, as in `foo = foo || {}`, is reported; the order is the source's, not the run's, so a use in a function body that runs after the write but stands before it, as in `function f() { return cache; } cache = 1; return f();`, is still reported, a static-analysis limit that goes away once the script declares the name, as the `VF-IMP-007` guidance asks) and any name used in a `with` statement's body are not reported (the script's names outside that body are). A `typeof` operand alone (`typeof foo`) is feature detection, not a read; a use the `typeof` guards (`typeof foo === 'function' ? foo() : 0`) is still a call or read and is reported |
| `getConfig(…)`, `getConfiguration(…)`, definition readers, `getLastResult()` | `ELS3-JS-HOST-FUNCTION-MISSING` (`ComponentName`: the function) | Pass the value in as a workflow input, or capture the producing output into a variable. A host that rebuilt `getConfig`, `getConfiguration`, a definition reader or `getLastResult` registers it under the same name with a namespace prefix (`acme.getConfig`), and the call converts instead |
| The instance-name readers (`getWorkflowInstanceName`) | `VF-IMP-005` | Pass the value in as a workflow input. They are never matched to a host function |
| `set{Name}(…)` where `Name` is a standalone workflow's input and no variable has the name (Elsa 3 generated `set{Name}` for variables only; inputs are read-only, so a call that ran in Elsa 3 was a custom function) | `ELS3-JS-HOST-FUNCTION-MISSING` (`ComponentName`: `set{Name}`) | Copy the input into a declared variable and set that variable. If `set{Name}` was a custom function, register it under the same name with a namespace prefix (`acme.setStatus`), and the call converts instead; the converter's own setters (`setInput`, `setOutcome`, …) are never matched. In a standalone workflow where a variable has the name too, `set{Name}` writes the variable, as in Elsa 3, while `get{Name}` reads the input; in a reusable workflow `get{Name}` is ambiguous (`VF-IMP-002`), and `set{Name}` is refused as ambiguous too (`VF-IMP-002`) |
| `setVariable`, `set{Name}(…)`, mutating a value read from the workflow, in an input expression | `VF-IMP-005` | Move the assignment into a Set Variable activity, or into a RunJavaScript, whose script can set variables. Elsa 4 input expressions only read. Only the target's object chain decides whether a change reaches the workflow, here and in a RunJavaScript body: a computed key only reads, so a change to a local object whose key reads a variable (`var r = {}; r[getOrder().id] = 1`) converts, while a change made inside the key is checked as it would be on its own: refused in an input expression, converted like any member change in a RunJavaScript body (#6222) |
| In an input expression, a change to a value read from a variable through a local name or a member, where the value itself is not the assignment target: `var o = getOrder(); o.status = 'Paid'`, `delete o[key]`, `items.push(x)`, `getOrder().lines.sort()`, `Object.assign(getOrder(), …)` (#5894) | `ELS3-INPUT-CHANGES-VARIABLE` | Elsa 3 handed an object live, so the change reached the variable, and an array as a copy, so it did not. Both are usually declared `Object`, so the converter refuses either; Elsa 4 faults on either with `VF-BIND-001`. If later steps rely on the change, move it into a Run JavaScript step before the input; otherwise change a local copy (`items.slice()`, `Object.assign({}, order)`, `JSON.parse(JSON.stringify(value))` for a change to a nested member or an array element). Only a change the expression itself makes counts: a value passed to an unknown function, or a callback, is not refused (the run-time guard still applies), and the check runs only when the expression has no other refusal |
| A Set Variable activity that writes a variable of another type than text, a number or a Boolean (`DateTime`, `Guid`, a list, ...) from a JavaScript expression, or a Liquid template into a variable that is not `String` | `ELS3-SET-VARIABLE-TYPED-FROM-EXPRESSION` | Elsa 3 converted what the expression gave to the variable's type when it stored it, and the converter cannot repeat that conversion. In Elsa 3, make the variable `Object`, then check what the expression gives and every reader of the variable; where a reader needs the old form, make the expression produce it. JavaScript into a `String`, `Boolean`, `Int32`, `Int64`, `Double` or `Decimal` variable converts: the converted script ends in the conversion Elsa 3 did, unless it shows that its value has the type already. A value Elsa 3 could not convert, or one a script cannot give exactly (an integer above 2^53, a very large or small number as text, a date as text), fails the activity and names the variable. A number becomes text with a decimal point, whatever the server's culture. A Liquid template into a `String` variable converts: a template always gives text |
| An activity output captured into a variable of another type: a Run JavaScript result or an Event payload (`Object`) into a `String` variable, a status code (`Int32`) into a `String` variable; in a standalone workflow and in a reusable one | `ELS3-CAPTURE-INTO-ANOTHER-TYPE` | Elsa 3 stored the value as the output gave it and converted it to the variable's type only when the workflow was loaded again after a suspension; Elsa 4 does not convert on a capture, and the converter does not choose a conversion for the author. In Elsa 3, give the variable the output's type or `Object`, then check every reader of the variable. Converts as before: the same type (`Int32?` into `Int32`, a list into an array of the same element), a variable of type `Object`, and a capture whose conversion is decided (ParsedContent into `Object`, as JSON) |
| In a RunJavaScript body of a reusable workflow, `setVariable('<input>', v)` or `set{Input}(v)` for one of the reusable workflow's inputs (Elsa 3 held them as local variables) | `VF-IMP-005` | Declare a variable, initialize it from the input, and write that variable. A reusable workflow's script writes its own variables as a workflow's script does (spec 1241); its inputs are read-only |
| `setVariable('x', v)` for a variable the workflow does not declare (Elsa 3 created it on its first write) | `ELS3-SETTER-UNDECLARED-VARIABLE` | Declare the variable in the Elsa 3 workflow |
| `setVariable` or a setter for a loop's own `CurrentValue`, a whole assignment `variables.x = v` or `getVariable('x')++` in a RunJavaScript body | `VF-IMP-005` | Use `setVariable('x', v)`; store the loop's current value in a variable and set that |
| `setCorrelationId`, `setWorkflowInstanceName` outside supported inline bodies | `VF-IMP-005` | Move the call into a supported Run JavaScript body or use an intrinsic activity |
| `get{Output}From{Activity}()`, `getOutputFrom`, a computed input or output name | `VF-IMP-005` / `VF-IMP-006` | Capture the output into a variable and read the variable; use literal input and output names |
| A literal variable read that a loop's own value of the same name would capture in Elsa 4 | `VF-IMP-010` | Rename one of the two |
| A read of a For/ForEach per-pass `CurrentValue`/`CurrentIndex` where a scope between the read and the loop declares the Elsa 4 name it converts to (`currentItem`, `currentIndex`, `index`) | `VF-IMP-010` | Rename that scope's variable (#5873) |
| A read of a For/ForEach per-pass `CurrentValue`/`CurrentIndex` whose value in Elsa 3 depended on what ran before: a variable further up (such as the enclosing container's, for a body that is no container) that hides the pass only from a JavaScript lookup before the workflow suspends; an inner loop declaring the name that may run before the read, or (where the read would reach the pass value) a reusable activity anywhere in the body (which runs inline and may hold such a loop); another loop or reusable activity that may run alongside it (`Parallel`, `Fork`, unconnected Flowchart branches) and overwrite the same Elsa 3 variable; an earlier loop's leftover variable that decides whether a variable of that name hides it, including a read outside any loop where a loop whose body is no container may have run before it; a declared variable with the per-pass variable's Elsa 3 id; or, in a reusable workflow, a body variable of the name that a calling loop's pass held above it may sit behind | `VF-IMP-002` | At the start of the loop body, copy the loop's value into a variable with a name of its own and read that (#5873) |
| A computed variable name (`getVariable(expr)`, `variables[expr]`, a computed `setVariable`, or the `variables` root used as a value) inside a For/ForEach body, or where a loop whose body is no container left its last pass behind, where it could reach the loop's per-pass `CurrentValue`/`CurrentIndex` | `ELS3-ACTIVITY-VALUE-OUTSIDE-CONTRACT` | Use a literal name, such as `getVariable('CurrentValue')` (#5873) |
| A script that declares its own `args` or `variables` around a converted read, a Liquid loop variable named `variables`, or a Liquid input or output named `variables` | `VF-IMP-002` | Rename the script's own name, or the input or output (#3296) |
| A variable or input whose accessor is a built-in name (`CorrelationId`) | `VF-IMP-002` | Rename it |
| lodash `_`, `moment`, CLR globals, Elsa 3 `args` | `VF-IMP-005` | Rewrite with plain JavaScript and declared reads |
| A reusable workflow uses a variable it does not declare: `getOrder()`, `getVariable('Order')`, `setOrder(…)`. Elsa 3 ran a reusable workflow inside its caller, so the name could reach the caller's variable (#6321) | `VF-IMP-001`, `ELS3-JS-HOST-FUNCTION-MISSING` for the generated functions, or the undeclared-setter code for `setVariable` | Add an input for a read and an output for a write, and connect them in each workflow that uses the reusable one |
| Any other undeclared function, including a `get{Name}()` or `set{Name}()` no variable or input has (`getCustomerData()`) | `ELS3-JS-HOST-FUNCTION-MISSING` (`ComponentName`: the function) | If the host rebuilt it for Elsa 4, register a host function named `<prefix>.<name>` (for example `acme.getSettings`). If it came from a JavaScript text the Elsa 3 host ran in every script engine, add that text to the Elsa 4 host as a JavaScript library under a namespace you choose (the `Libraries` setting of the `JavaScriptJintEngine` feature, spec 1252; a library holds function declarations only); the call then converts to `<namespace>.<name>`. Otherwise replace it with plain JavaScript, or move it into an activity |
| A call of a standard JavaScript or CLR global, or a converter-owned name, that Elsa 4 does not run | `VF-IMP-005` | Replace it with plain JavaScript, or move it into an activity; a host function cannot take it over |
| Syntax that only parses in sloppy mode: `with`, a legacy octal literal such as `010`, duplicate parameter names, `delete` of a variable, a reserved word such as `let`, `static` or `yield` as a name | `VF-IMP-007` | Rewrite it without that syntax (write `0o10` or `8` for an octal literal). Elsa 4 runs JavaScript in strict mode. The message names no position: the strict parse runs on the converted source |
| A function declared inside a block (`if (x) { function helper() {} }`) and used outside that block, within the script or function body that encloses the block; or declared in a block while that body also declares its name with `var`; or declared in a block while an enclosing scope outside the block (this function, an outer one or the script) declares its name with `var`, `let`, `const`, `function` or `class`, and used outside the block within the enclosing body (`function outer() { if (c) { function h() {} } return h; } var h = 1;`) | `VF-IMP-007` | Declare the function at the top of the script or of its enclosing function. Elsa 3's sloppy mode made it visible in the whole function (and assigned it to a `var` of its name when the block ran); Elsa 4's strict mode scopes it to the block. A use outside that body (another function, another IIFE) named the Elsa 3 global and is reported as `ELS3-JS-HOST-FUNCTION-MISSING`; where an outer scope declares the name, a use outside the block read the block's function (or `undefined`) in Elsa 3 and reads the outer declaration in Elsa 4. A block function used only inside its block converts; a parameter of the name of the enclosing function, or a `let`, `const` or `class` of the name in the enclosing body or a block between (`const h = 1; if (c) { function h() {} } return h;`), stops this in Elsa 3 too, so both engines read that declaration and it converts |
| An assignment to a name the script never declares (`total = 1`) | `VF-IMP-007` | Declare it with `let` first. Elsa 3 created a global; Elsa 4's strict mode fails |
| `this` or `arguments` outside a function | `VF-IMP-007` | Read the value through `getVariable`, `getInput` or a local variable |
| Changing `arguments[i]`, or a parameter, in a function that reads `arguments` | `VF-IMP-007` | Copy the value into a local `let` variable and change that. Elsa 3 kept them linked; Elsa 4 does not |

Known differences that convert without a diagnostic, because they depend on how the script is called or on the data:
- `this` in a function called without a receiver was Elsa 3's global object; in Elsa 4 it is `undefined`.
- With the converter's default `ApplyElsa3NullPolicies=true`, undefined object members retain their keys as null,
  and null bound to a supported non-nullable scalar uses its type default (`0`, `false`, enum zero).
  With that option off, undefined object members are omitted (#3170) and null bound to a non-nullable input
  is refused with `VF-ACT-004` (#3172). See [workflow value policies](../../../../docs/reference/workflow-definition-values.md).
- Elsa 3 handed scripts mutable .NET values; Elsa 4 hands them frozen JSON values.

## Missing, blank and deliberately null members (spec 267 follow-up)

A JavaScript, Liquid or Variable expression without a script or variable converts as the typed null that Elsa 3 evaluated it
to (#6682).

The built-in map distinguishes missing/defaulted Input wrappers (`{}`, typeName-only and typed `expression:{}`) from a
resolved typed Literal with a null or omitted value. Malformed expression metadata is refused, and a memory-only input
wrapper converts as null. A valid expression takes precedence over serialized memory-reference metadata, which the
legacy loader ignores; valid Variable expressions retain declaration-ID lowering. Explicit collections and the String
text `"null"` cannot acquire a declared default by being classified as unbound.

| Member | Conversion |
|---|---|
| Both HTTP request ContentTypes | Missing/defaulted or null with potentially non-null Content refuses the legacy no-body mismatch. Blank ContentType with potentially non-null Content refuses the selected 3.6 JSON writer's header difference: Elsa 4 appends a charset parameter. Known-null Content retains no body. |
| Both HTTP request Contents (spec 1250) | Elsa 4 sends empty text as an empty body, as Elsa 3 did. Elsa 3 stored every Content as `Object` and picked the writer by exact media type, so the content type decides: literal content (empty included) converts whatever the content type; for a literal JSON, text or XML content type, Liquid content, a String variable, and a static `Object` value (its authored text, sent as is) convert. JavaScript for the JSON writer (`application/json`, `text/json`, or any type no other writer claims) becomes a String script that sends a string as is and any other value as its JSON text; for the text and XML writers, a script that sends a string as is and faults at run time on any other value (`ELS3-BEHAVIOUR-HTTP-CONTENT-TEXT-ONLY`). A form content type, a computed content type, and a Variable of a non-String type refuse with guidance for each (`application/octet-stream` is the JSON fallback: Elsa 3.6.3 never registers its binary writer). |
| Both HTTP request RequestHeaders / Authorization (spec 1250) | Elsa 4 reads one string or an array per header, so a literal or static `Object` map (several values included) and a JavaScript map convert (a string result is parsed as JSON, as Elsa 3 did); a Liquid map refuses. An `Authorization` that is not blank refuses with guidance to use an http connection, whatever its source (#6339): the host takes credentials from a connection only. A fixed credential (`Literal` or `Object`) refuses as `ELS3-ACTIVITY-HTTP-AUTHORIZATION-LITERAL`, also when a fixed header map names Authorization. A fixed map that names `X-Api-Key`, `Cookie` or `Proxy-Authorization` refuses as `ELS3-ACTIVITY-VALUE-OUTSIDE-CONTRACT`, each with its own guidance: an API key connection, an API key connection for one fixed cookie value, or the proxy setup of the host. The names in a header map that is computed at run time are not known here. Elsa 4 refuses the four when the converted workflow is saved or imported if the script writes the name out, which refuses a whole collection import, and otherwise when the step runs, before a request is sent. `DisableAuthorizationHeaderValidation` is dropped, because no `Authorization` is carried. |
| WriteHttpResponse ResponseHeaders (#6343) | A header map as for the request headers. A literal holding null sends no extra headers, as in Elsa 3; a member that is null itself refuses, because Elsa 3 faulted on it. |
| Both HTTP request ParsedContent / Result (spec 1250) | A ParsedContent capture into an Object workflow variable captures `ResponseBody` with a `Json` conversion, with `ELS3-BEHAVIOUR-HTTP-PARSED-CONTENT-JSON` (an empty or non-JSON response faults the capture; a JSON body under a non-JSON content type is parsed where Elsa 3 returned the text). A ParsedContent capture into a String workflow variable captures `ResponseBody` as it is, the body as text, with `ELS3-BEHAVIOUR-HTTP-PARSED-CONTENT-TEXT` (Elsa 3 stored null for an empty body, a file for a content type that is not JSON, XML, text/plain or text/html, and read the bytes as UTF-8 whatever charset the answer named, where Elsa 4 reads the named charset and fails the activity when the host does not know it). Other variable types and captures into anything that is not a workflow variable refuse with guidance. A Result capture that nothing uses is dropped: Elsa 3's value was the live response object, which was never persisted, so the capture changed nothing (#6418). Every read of the variable or memory slot it was captured into (a binding, a JavaScript or Liquid expression that names it or its generated accessor, a computed variable read) refuses where it is read, with guidance to capture StatusCode, ParsedContent or ResponseHeaders instead; a capture into a container variable, into an id declared more than once, or into an undeclared slot with the id of a loop's per-pass variable refuses at the capture. Both activities take their `Timeout` from the converter setting `SourceHttpTimeout`, the time-out of the Elsa 3 server's HTTP client; without it each request refuses with `ELS3-ACTIVITY-HTTP-TIMEOUT-UNKNOWN` (#6341). |
| FlowSendHttpRequest.ExpectedStatusCodes | Missing/defaulted and bare JSON null emit `[200]`. Literal null, blank, `[]` and JSON-list text `[]` refuse: legacy Done on 404/500 differs from target Failed. A nonempty list keeps one outcome per code (#6306): a `Literal` (or bare, unwrapped JSON array) of numbers, or an `Object` (or obsolete `Json`) value whose items are numbers or quoted integers (`["200","201"]`, read as Elsa 3's `IntegerJsonConverter` reads them), whatever its declared type (`Int32[]`, `List<Int32>`). It is stored as distinct `List<Int32>` numbers. Quoted items in a `Literal` (Elsa 3 faults on them), an expression, and a misspelled expression type such as `literal` (Elsa 3 ran its default `[200]`) refuse. A connection on a code the list does not name refuses as one Elsa 3 never fired. |
| For.OuterBoundInclusive / Delay.TimeSpan | Missing/defaulted and bare JSON null retain true/one minute. Literal null/omitted Literal value and blank literals emit false/explicit zero duration. |
| Timer.Interval | Missing/defaulted and bare JSON null retain one minute; authored intervals must be positive literals. Null, blank, zero, negative and invalid intervals refuse. |
| Both HTTP Methods / WriteHttpResponse.StatusCode | Missing/defaulted retain GET/200. Method literal null retains GET; authored whitespace refuses. Response status literal null, nonpositive/invalid literals and unproven computed ranges refuse; positive literal statuses remain raw. |
| Cron.CronExpression / RunJavaScript.Script | Missing/defaulted and blank uses refuse with guidance about disabled/no-work source behavior and the converted authoring contract. Fault.Message retains its accepted silent text difference. |

Refusals name the original member and an edit in Elsa 3 terms. Null refusals use `ELS3-ACTIVITY-NULL-UNCONVERTIBLE`;
other source shapes use the existing value-contract family, without a duplicate required-input refusal. Custom maps
without these optional corrections keep their existing contracts. Runtime defaults, outcome selection and S-2's
portable null/missing/undefined policies are unchanged.

## Nesting budget

A converted workflow is stored as JSON, and System.Text.Json reads at most 64 levels by default. A node needs up to 6
levels for its own bindings, so an activity node may sit at most at **JSON level 58**; the root node sits at level 2.

Each container adds the levels its native structure puts between it and its children:

| Container | Levels per container | Deepest uniform nesting |
|---|---|---|
| Sequence, Flowchart (`structure > payload > activities > [i]`) | 4 | 14 containers |
| If, While, For, ForEach (`structure > payload > then`/`body`) | 3 | 18 containers |
| Parallel, Switch (`structure > payload > branches`/`cases > [i] > activity`) | 5 | 11 containers |

Mixed nesting adds up: an activity is convertible when 2 plus the levels of all its ancestor containers is at most 58.
For example, 4 Parallels (20) inside 8 Sequences (32) put a node at level 54, which converts. A deeper node is
`ELS3-ACTIVITY-NESTING-TOO-DEEP`, and the message names the level reached. A binding value that is itself deeply
nested JSON can still exceed the limit at a convertible depth; the import then fails before anything is committed.

## Converter revision

An imported Elsa 3 version n becomes Elsa 4 version `{n}.{R}.0`, where R is `Elsa3ConverterRevision.CurrentRevision`
(spec 235 R-8, #3921). At revision 0 the Elsa 4 version id is the Elsa 3 version id and a reusable's activity version
id derives from it alone, as every import did before revisions existed. From revision 1 on, both ids and the draft ids
derive from the Elsa 3 version id and R, so the same export imported after a converter upgrade adds `{n}.{R}.0`
beside `{n}.{R-1}.0` instead of colliding with it (`ELS3-REUSABLE-IDENTITY-COLLISION`); nothing the earlier revision
wrote is changed or unpublished. Bump the revision in the change that makes the converter emit different content for
the same input, never otherwise, and only once a released converter may have been used for durable imports. Before
GA no host keeps durable imports, so the revision stays 0 and rebuilding the store is the upgrade path (spec 235
R-10). An older Elsa 3 version of a reusable whose `{m}.{R}.0` would be below a newer version that is already
published is refused by the activity version bump rule and skipped with its dependents; the versions imported at the
earlier revision keep running.

## Registration

`Elsa3MappingFeature` registers the following:
- the built-in map as a singleton;
- the resolver, the replaced-type index, the normalizer and the converter, all scoped;
- one `IElsa3NodeRewrite` per rewrite strategy;
- the mappers and value-flow services;
- the importer and the reusable-activity materializer;
- the converter revision (`IElsa3ConverterRevision`), with `TryAdd`.

The replaceable contracts are listed in its [extension-point catalog](EXTENSION_POINTS.md).

### Workflow state in supported script bodies (spec 1234)

Direct `setOutput(name, value)`, `setCorrelationId(value)` and `setWorkflowInstanceName(value)` calls lower to the native
`workflowState` body capability. Same-body correlation/name getters read pending assignments. Arguments retain source
order and run once; setters still return undefined. Output assignments use Any JSON and preserve destination storage
and protection minima. Effects share the step's checkpoint with variables/results; failed evaluations save none.

Literal empty/whitespace identities refuse import with `ELS3-STATE-IDENTITY-NORMALIZATION`. Computed identities use the
once-evaluated generic `requireExactIdentity` guard and runtime `VF-STATE-005`; native identity setters retain their normal
whitespace-to-null contract. Use explicit null or a nonblank string. Input-expression writes, helper aliases, root
collisions, spread/wrong arity, `setInput` and `setResult` remain refused. A script in a closed reusable body does not set running-workflow
state; the body's Set Output, Correlate and Set Name activities do (spec 1244). A reusable body's script does set its own
variables (spec 1241).
