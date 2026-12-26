# Member decisions: Elsa 3 → Elsa 4 activity map

Decision record for [spec.md](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/236-elsa3-activity-map/spec.md) FR-002. Every Elsa 3 activity member is classified here by rule; the map and its
coverage test must implement exactly this table. Agreed with the maintainer on 2026-10-13.

**Sources.** Elsa 3: elsa-core `5b0c2d73` (the parity report's baseline; no Input/Output/Port declaration differs
from `release/3.6.3`). Elsa 4: elsa-foundation `6768753c7`, `Essentials/src/Activities/**` (inputs are `[ActivityInput]`
properties, the `Key` argument wins; outputs are `[Output]` properties on the activity's result type; slots are
`[ActivityChildSlot]`). Usage counts are from the 36 Elsa 3 workflow definitions of the JTest suite
(`JTEST-nexxbiz/workflow-definitions`). The parity evidence `elsa3-surface.json` lists spurious `Result` outputs on
non-generic activities and misses plain properties and `SetOutput`; this table corrects it.

## Rules

| Rule | Meaning | Outcome |
|---|---|---|
| **R1 Carry** | Same member, or a rename, or an Elsa 3 port carried into an Elsa 4 child slot | Converted |
| **R2 Default flip** | Elsa 4's default differs from Elsa 3's effective value | Converted; the Elsa 3 effective value is emitted explicitly when the Elsa 3 node leaves the member unset |
| **R3 Removed input** | Input or serialized property with no Elsa 4 counterpart | Removed only when absent or a literal equal to the Elsa 3 default (or, where stated, the value Elsa 4 behaves as); otherwise **unconvertible** |
| **R4 Lost output** | Output with no Elsa 4 counterpart | Removed when nothing captures it (no memory reference, no expression reads it); captured → **unconvertible**, unless an exact projection is listed |
| **R5 Narrowed contract** | Elsa 4 accepts a narrower value (literal only, string only, JSON only, int instead of enum, secret reference only) | Converted when the bound value provably fits, judged by its literal value or its declared Elsa 3 `typeName`; otherwise **unconvertible** |
| **R6 No counterpart** | Activity, or a use of it, that Elsa 4 cannot express | **Unconvertible** |
| **R7 Structure** | Structure Elsa 4 needs but Elsa 3 does not carry | Converted; generated deterministically |
| **R8 Graph-level** | Outcomes, connections, joins, forks, start node | The map carries the data; graph conversion applies it ([spec 239](https://github.com/elsa-workflows/elsa-foundation/blob/2e994579112fb01293ac4055591416990131a8bb/specs/239-elsa3-flowchart-connections/spec.md), #2705). Flowcharts convert with their connections; FlowFork, FlowJoin and Start become fan-out connections, implicit joins and the start node |
| **R9 Display only** | Member with no behaviour | Removed without a diagnostic. Only the members listed under R9 below |
| **W Runtime difference** | Converted faithfully by contract, but Elsa 4 behaves differently at run time in a way the JSON cannot reveal | Converted with a **Warning** diagnostic naming the difference (one per node per difference) |

"Unconvertible" means an Error diagnostic with a stable code; the item is not converted.

## All activities: members of the Elsa 3 base `Activity`

| Elsa 3 (JSON) | Elsa 4 | Rule |
|---|---|---|
| `id` | `ActivityNode.NodeId` | R1 |
| `nodeId` (hierarchical path) | derived; not stored | R9 |
| `name` | — | R9 |
| `metadata` (designer position, size, display text) | layout sibling (out of scope) | R9 |
| `type`, `version` | `ActivityVersionId` via resolution (spec FR-007, FR-008) | R1 |
| `customProperties.canStartWorkflow` | `CanStartWorkflow` input on HttpEndpoint and Event; Cron and Timer are start-only | R1 where the input exists; on Cron/Timer `true` is required (else R6, mid-flow wait). Elsewhere (a non-trigger) R8: Elsa 3 only uses the flag to pick a flowchart's start when no trigger fired (`Flowchart.GetStartActivity`, 3.5.3), so graph conversion reads it for `startNodeId` and it is then dropped (spec 248; was R3, amended 2026-10-19 with the maintainer) |
| `customProperties.runAsynchronously` | — | dropped: Elsa 3 read it only for an activity of kind Task, and Elsa 4 runs none of the built-in ones in line (#7173) |
| `customProperties.commitStrategy` | — | R3 (default absent) |
| output `converter {id, settings}` | `ArgumentState.Conversion` (Auto/None/Json/Xml/Profile) | R5: Auto/None/Json/Xml carried; any other converter id → unconvertible |

## Control flow

| Activity.member | Kind | Elsa 4 | Rule | JTest |
|---|---|---|---|---|
| If.Condition | input | `Condition` | R1 | 1 |
| If.Then / If.Else | port | slots `If.Then` / `If.Else` | R1 | 1 / 1 |
| If.Result | output | — | R4 | 1 (not captured) |
| If outcome `Done` | outcome | `True`, `False` (no `Done`) | R8: a `Done` connection becomes connections from both `True` and `False` | — |
| While.Condition | input | `Condition` | R1 (no warning since 2026-12-10: Elsa 3 re-read the condition every pass too) | 1 |
| While.Body | port | slot `While.Body` | R1 | 1 |
| For.Start / End / Step | input | same | R1 (+ **W**: Step 0 now faults) | 3 |
| For.OuterBoundInclusive | input | `EndInclusive`, default false | R1 rename + R2 (emit `true` when unset) | 3 (true, "True", "False") |
| For.Body | port | slot `For.Body` | R1 | 3 |
| For.CurrentValue | output | — (scoped `index`) | R4; references to it in the body lower to `index` (spec FR-004) | 3 captured → lowered |
| ForEach.Items | input | `Collection` | R1 rename; a binding Elsa 3 read as a value (a literal, an Object expression or its obsolete name `Json`, or a bare value without the typed wrapper) → R5 (#6010): it converts to the JSON array of the items Elsa 3.6.3 iterated (`ObjectConverter` into `ICollection<object>`). The value is read as text: a string as written; a JSON array or object as its JSON, without its `_type` metadata; a bare value as its JSON text (`true` as `True`); an Object expression's true/false as `True`/`False`, and its number as a decimal written with digits alone (`1e2` as `100`). An expression type of JSON null is `Literal`. Text that starts, after white space, with `[` or `{` is read as JSON with Elsa 3's reference metadata: a `{"$id", "$values"}` object is a list, and an item whose first property is a lone `$ref` is the earlier item it names; metadata names match as written, in their exact letter case. Any other text gives its characters, one pass each. A bare value is read twice, as Elsa 3 read it when it loaded the workflow and again on every run: the list the first read gives, without its `_type` metadata and with each half of a character outside the Basic Multilingual Plane as U+FFFD, is read again, and the value converts to that second read's items. Refused, `VALUE-OUTSIDE-CONTRACT`, where Elsa 3 faulted on every run (blank text; a typed literal number or true/false; text it could not read as a JSON array, its reference metadata included; a bare value whose second read failed, such as a `$ref` that repeated an item with its `$id`; a wrapper without `typeName`, expression or expression type, or with an expression type in another letter case), where it could not load the workflow (a `_type` object around an `items` or `values` list, or a repeated property name, in a JSON value or in the list a bare value gave; an expression or expression type of the wrong JSON kind; a literal or Object expression number too large for a decimal; an escaped half of a character outside the Basic Multilingual Plane, in the binding or in a bare value's JSON text; a bare value it could not read as a list, or that holds itself through `$ref`), where the items depended on the Elsa 3 host's culture (an Object expression number with a sign or decimal separator), or where Elsa 4 cannot hold an item (half of a character outside the Basic Multilingual Plane in a literal's or Object expression's text, a list that holds itself); in a loop without a body (no `body`, `body` null, or a body that ran no activity: a Flowchart whose lower-case `activities` is missing, null or empty, as its converter read no other spelling, or a Sequence with no `Activities` member in any letter case or whose last such member, the one Elsa 3 bound, is an empty list; the empty Flowchart or Sequence the designer wrote for an untouched port is one) no activity read an item, so it converts those last two to an empty list. That is faithful only because a later read of the loop's `CurrentValue` stays refused (`OUTPUT-NOT-REPRESENTABLE` for a capture, `VF-IMP-001` for `getVariable`), so no workflow sees that Elsa 4 runs no pass. A literal (its expression type `Literal` in any letter case) or an Object expression without a value, whatever the JSON kind of its `typeName`, is refused `NULL-UNCONVERTIBLE`, ahead of the letter-case refusal above; one whose binding holds an escaped half character is refused as Elsa 3 could not load it. A script or variable binding is carried | 1 |
| ForEach.Body | port | slot `ForEach.Body` | R1 | 1 |
| ForEach.CurrentValue | output | — (scoped `currentItem`, `currentIndex`) | R4; references lower to `currentItem` / `currentIndex` | 1 captured → lowered |
| ParallelForEach | activity | `ParallelForEach` | R1 + **W** `ELS3-BEHAVIOUR-PARALLEL-FOREACH-BOUNDED` (1,000 items, 16 passes at once) (#5832; was R6) | 1 |
| ParallelForEach.Items | input | `Collection` | R1; null → no binding; any other value (a literal, an Object expression, a bare value) → R5 refused: Elsa 3 read it as text and ran no pass | 1 |
| ParallelForEach.Body | port | slot `ParallelForEach.Body` | R1 + **W** `…-NO-BODY` without a body | 1 |
| Sequence.Activities | port | slot `Sequence.Activities` | R1 | — |
| Sequence.Variables | prop | structure `variables` (one storage driver) | R7; a variable whose storage driver Elsa 4 lacks → unconvertible | — |
| Parallel.Activities | port | `branches[{name, activity}]` | R1 + R7 (branch names generated) | — |
| Parallel.Variables | prop | — | R3 (default empty) | — |
| Parallel (Break inside a branch) | — | Break does not cross Parallel | **W** | — |
| Fork.Branches | port | Parallel `branches` | R1 + R7 | 0 |
| Fork.JoinMode | input (default WaitAll, verified in elsa-core `5b0c2d73`; enum WaitAll = 0, WaitAny = 1) | Parallel `threshold` (absent or WaitAll → null, WaitAny → 1) | R1; WaitAny → null when every branch is one activity that never waits, as Elsa 3 then ran them all; warned (`FORK-WAIT-ANY-CANCELLATION`) when only some branches wait | 0 |
| Switch.Cases[].Label | prop | `cases[].match` | R1 | 1 |
| Switch.Cases[].Condition | prop | — (one `Value`, compared to `match`) | R7: synthesize `Value` returning the label of the first true case (MatchFirst) | 1 |
| Switch.Cases[].Activity | port | slot `Switch.Case[{match}]` | R1 | 1 (2 cases) |
| Switch.Default | port | slot `Switch.Default` | R1 | 1 |
| Switch.Mode | input | structure `mode` (absent = MatchFirst) | R3: literal `MatchFirst` or absent is removed; literal `MatchAny` → Elsa 4 `MatchAny` (spec 1208 FR-028); a JavaScript mode → `MatchAny` with mode-guarded case conditions (spec 1246); another expression language → unconvertible | 1 (JavaScript mode, spec 1246) |
| Switch.Output | output | — (never assigned in Elsa 3) | R4 | 1 |
| Switch outcome `Done` | outcome | `<match>`, `Default` | R8 | — |
| Flowchart.Activities | port | slot `Flowchart.Activities` | R1 | 49 |
| Flowchart.Variables | prop | structure `variables` | R7 (as Sequence) | 49 |
| Flowchart.Connections | prop | `connections[{source, target}]` | R8 (spec 239); `vertices` and target ports R9 | 34 files |
| Flowchart.Start / start resolution | port | `startNodeId` | R8 (spec 239: Start target, first start-capable child, first child with no inbound connection, first child) | — |
| Flowchart execution mode (`Flowchart:ExecutionMode`) | custom prop | — (global join policy) | R3 (default absent) | — |
| Break | activity | `Break` (outcome) | R1 + **W** (does not cross Parallel) | 0 |

## Flow-model activities

| Activity.member | Elsa 4 | Rule | JTest |
|---|---|---|---|
| FlowDecision → If | `If` with no slots | R1 | 46 |
| FlowDecision.Condition | `If.Condition` | R1 | 46 |
| FlowDecision outcomes True/False | If `True`/`False` | R1 | 92 connections |
| FlowSwitch → Switch | `Switch` | R1 | 1 |
| FlowSwitch.Cases `[{label, condition}]` | `cases[{match}]` + synthesized `Value` | R7 (as Switch) | 1 |
| FlowSwitch.Mode | — | R3 (as Switch.Mode, including the JavaScript mode of spec 1246) | 1 (MatchFirst) |
| FlowSwitch outcomes labels, `Default` | match values, `Default` | R1 | 3 connections |
| FlowFork | fan-out connections | R8 (spec 239); branches by expression → R6 (`UNSUPPORTED-MODE`) | 4 |
| FlowJoin.Mode (WaitAny default, WaitAll, WaitAllActive) | implicit join of what follows | R8 (spec 239): WaitAllActive converts; WaitAny with mutually exclusive branches, straight branches that all wait (Parallel, threshold 1) or branches of one activity that never waits; WaitAll only when every branch provably runs; else `GRAPH-JOIN-UNSUPPORTED` | 7 |

## Primitives, terminals and intrinsics

| Activity.member | Elsa 4 | Rule | JTest |
|---|---|---|---|
| WriteLine.Text | `text` | R1; unset or empty → R2 `""` (Elsa 3 writes an empty line; spec 248, amended 2026-10-19) | 39 |
| ReadLine | — | R6; `Elsa.ReadLine` is registered, but no 4.0 host can run it | 0 |
| Log.Message / Level / Category | `message` / `level` / `category` | R1 + R2 (emit `""`, `"Information"`, `"Process"` when unset; a null Level emits `"Trace"`, as Elsa 3 ran; a null Message is refused, because Elsa 3 faults on it). Spec 1254. Every converted Log carries W `LOG-DESTINATION` | 0 |
| Log.Arguments | `arguments` | R5 (JSON only); bound → W `LOG-ARGUMENTS-BY-NAME` (spec 1254 FR-017) | 0 |
| Log.Attributes | `attributes` | R1 | 0 |
| Log.SinkNames | none | R3: absent, null or `[]` converts; a name or an expression is refused with guidance (spec 1254 FR-018) | 0 |
| Fault.Code / Category / FaultType / Message | `code` / `category` / `faultType` / `message` | R1 + R2 (emit `"0"`, `"General"`, `"System"` when unset; Message has no Elsa 3 default) | 0 |
| SetVariable.Variable | `elsa.intrinsic.set@1` `variable` (`VariableReference`) | R7 (declaring scope computed) | 20 |
| SetVariable.Value | `value` | R1; unbound or null → unconvertible (required) | 20 |
| SetOutput.OutputName | see below | R5 (literal only) | 10 |
| SetOutput.OutputValue | see below | R1 | 10 |
| SetOutput in a plain workflow | `elsa.intrinsic.set-output@1` (`name`, `value`); writes the running workflow's output | R1 | — |
| SetOutput in a reusable workflow | naming a declared output: the graph's own `elsa.intrinsic.set-output@1` with the declared output's exact name; naming an undeclared output: refused, `ELS3-ACTIVITY-REUSABLE-UNDECLARED-OUTPUT` (spec 1244) | R5 (see "SetOutput in reusable workflows") | 1 file (`composition-workflow-as-activity-sub`) |
| Correlate.CorrelationId | `elsa.intrinsic.set-correlation-id@1` `value` | R1 | 19 |
| SetName.Value | `elsa.intrinsic.set-instance-name@1` `value` | R1; empty or unbound → unconvertible (required) | 1 |
| Finish | `elsa.intrinsic.finish@1` | R1 + R2 (`outcome = "Done"`) | 0 |
| Complete.Outcomes in a plain workflow | finish `outcome` | Only when the node is in the workflow's root flowchart and `Outcomes` is absent or one literal string; otherwise R6 | 1 |
| Complete.Outcomes in a reusable workflow | `Elsa.Activities.Graph.Runtime.Activities.Complete` `outcome` (spec 237); manifest schema 2 | Never finish (that would end the calling workflow). At any depth, absent/empty or one literal string → one `Complete` node with that outcome's reference key (`Done` → `done`, otherwise verbatim); the outcome is declared as an emitted contract outcome. Several outcomes or an expression → R6 (`UNSUPPORTED-MODE`). An outcome the definition does not declare → **W** (`OUTCOME-UNDECLARED`). See "Complete and End in reusable workflows" | 1 (`fail`/`succeed`) |
| End in a plain workflow | finish | Only when the node is in the workflow's root flowchart; otherwise R6 | 0 |
| End in a reusable workflow | `Complete` with `outcome = "done"` | Only in the workflow's root flowchart; otherwise R6 (amended by spec 239 FR-011: Elsa 3 End ends only its enclosing flowchart) | 0 |
| Reusable workflow's declared `Outcomes` | contract outcomes | `Done` is always declared (natural completion). A declared outcome that no `Complete` reaches is dropped → **W** (`OUTCOME-UNREACHED`) | — |
| Start | Flowchart `startNodeId` | R8 (spec 239); a Start leading to several nodes → `GRAPH-START-AMBIGUOUS` | 0 |
| Inline, DynamicActivity, NotFoundActivity, StateMachine | — | R6 | 0 |
| Workflow, CompositeWithResult as a node | — | R6 (a workflow-as-activity reference is a reusable reference, handled by the collection plan) | 0 |

## HTTP

| Activity.member | Elsa 4 | Rule | JTest |
|---|---|---|---|
| HttpEndpoint.Path | `Path` (required, fixed at publish) | R1 + R5 (literal) | 30 |
| HttpEndpoint.SupportedMethods | same | R5 (#6310): a fixed list (`String[]` or `List<String>`, literal, bare array or Object expression) → literal string list, ASCII names upper-cased; blank names, names with surrounding spaces (Elsa 3 never matched them) and duplicates (by lower case, as both route) dropped; text that is not JSON is one method name, unsplit, as Elsa 3 read it (`POST,PUT` routes nothing in either); no expression or a blank value → unbound, and a blank script → typed null (GET in all); a list left with no name (Elsa 3 routed nothing, Elsa 4 would route GET or the trimmed name) or a non-string list → `VALUE-OUTSIDE-CONTRACT`; a computed list → `VALUE-OUTSIDE-CONTRACT` on a start endpoint (Elsa 4 fixes its methods at publish), carried on a mid-flow endpoint (both evaluate it at run time; a run-time empty list or padded name is not checked) | 30 |
| HttpEndpoint.Authorize, Policy, RequestTimeout, RequestSizeLimit | same | R1 (no warning for RequestSizeLimit since 2026-12-10: Elsa 3 answered 413 itself too) | 30 |
| HttpEndpoint.FileSizeLimit, AllowedFileExtensions, BlockedFileExtensions, AllowedMimeTypes | the same inputs (spec 1247), checked before dispatch | R1 | 30 |
| HttpEndpoint.Expose…Outcome (4) | — | R3 (default false) | 30 |
| HttpEndpoint outcomes Request too large, File too large, Invalid file extension, Invalid file MIME type | — | R6 if a connection uses one (spec 239) | 0 |
| HttpEndpoint.Result | `Request` (`HttpRequestModel`) | R4 → projection `Request` only when its consumers read members `HttpRequestModel` has; otherwise unconvertible | 30 |
| HttpEndpoint.ParsedContent | `ParsedContent` (`JsonElement?`); a form post's fields since spec 1247 | R1 | 30 (22 captured) |
| HttpEndpoint.RouteData | `RouteData` | R1 | 30 (1 captured) |
| HttpEndpoint.QueryStringData / Headers | synthesized workflow variable `elsa3.http.{node}.query` / `.headers`, set right after the endpoint from `Request.Query` / `Request.Headers` in the Elsa 3 shape (one value → string, several → array); consumers bind to the variable | R7 ([plan](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/236-elsa3-activity-map/plan.md) D-11 to D-13). Elsa 3 values are a string or a string array; Elsa 4 values are always lists, and a binding cannot project a sub-path. Endpoint as root or in a single-child slot → R4 unconvertible | 30 (2 / 12 captured) |
| HttpEndpoint.Files / File | `Files` (`File` list) / `File` (spec 1247) | R1 | 30 / 13 (1 captured) |
| (Elsa 4) HttpEndpoint.ResponseMode | default `Async` (immediate 202) | R2: emit `Sync` | 30 |
| SendHttpRequest / FlowSendHttpRequest → `SendHttpRequest` | | R1 | 0 |
| .Url, .Method, .StatusCode, .ResponseHeaders, .ExpectedStatusCodes (flow) | same | R1 (Method `PATCH`/`OPTIONS` → R6; a computed Url declared `Uri`, `String` or untyped declares the Elsa 4 type, #6424) | 0 |
| .Content | `Content` (string) | R5 (string `typeName` or literal string) | 0 |
| .ContentType | default `text/plain` | **Maintainer decision (2026-10-13), a deliberate behaviour change:** when `Content` is bound and `ContentType` is unset, emit `application/json`. Elsa 3 sent no body in that case (`SendHttpRequestBase.cs:271-278` attaches content only when a content type is set); the maintainer judged that the intended behaviour. No diagnostic. When neither is bound, ContentType stays unbound | 0 |
| .Authorization | — (an http connection holds the credential) | R5: any value that is not blank → unconvertible, guidance to use an http connection; null or blank converts (#6339) | 0 |
| .DisableAuthorizationHeaderValidation | — | Dropped without a diagnostic: no Authorization is carried (#6339) | 0 |
| .RequestHeaders | same (one or several values per header, spec 1250) | R5; a fixed map that names Authorization, X-Api-Key, Cookie or Proxy-Authorization → unconvertible (#6339) | 0 |
| .EnableResiliency | — | R3 (default false) | 0 |
| .ParsedContent | `ResponseBody` (raw string) | Captured → unconvertible ("member semantics changed") | 0 |
| .Result (HttpResponseMessage) | — | R4 | 0 |
| outcomes `Failed to connect`, `Done` co-firing with status outcomes | `Failed`; single outcome | R8 + **W**. Superseded by spec 1208 (S-3), 2026-11: with expected status codes, `Done` maps onto every code and the unmatched status code (Elsa 4 has no `Done` there); the **W** now covers only "without expected codes, a non-2xx response goes to `Failed`" | 0 |
| non-flow .ExpectedStatusCodes[].Activity, UnmatchedStatusCode / FailedToConnect / Timeout ports | — (leaf activity) | R6 when any port holds an activity | 0 |
| WriteHttpResponse.StatusCode | `StatusCode` (int) | R5 (enum name literal → int) | 71 |
| WriteHttpResponse.Content | `Body` (JSON value) | R1 rename + R5: a literal, or a variable declared `String`, converts with any content type; a script with a typed declaration (`String`, `Int32`, …) → unconvertible, `VF-IMP-008` (Elsa 3 converted its result to that type; Elsa 4 takes it as returned; spec 256 FR-013, all activities). Any other value converts when `ContentType` is unset, blank, or exactly `application/json` or `text/json` (Elsa 3 sent JSON then, inferring `application/json`; Elsa 4 does the same); another JSON type (letter case, a parameter, `+json`) converts with **W** `ELS3-BEHAVIOUR-HTTP-RESPONSE-JSON-VARIANT` (Elsa 3 sent the type name, Elsa 4 the JSON). A non-JSON literal content type (Elsa 3 sent the value's type name), a computed content type, or `Byte[]`/`Stream` content → unconvertible (spec 256, #3050; was R5 string only, amended 2026-10-20 with the maintainer) | 71 |
| WriteHttpResponse.ContentType | same | R1; an expression with a blank script is a typed null (Elsa 3 evaluates it to null and infers the type; Elsa 4 infers it as well) (spec 256) | 71 |
| WriteHttpResponse.ResponseHeaders | `Headers` | R5: a header map as `.RequestHeaders`, with an array of values per header (#6343) | 71 |
| DownloadHttpFile, WriteFileHttpResponse | — | R6 | 0 |

## Scheduling

| Activity.member | Elsa 4 | Rule | JTest |
|---|---|---|---|
| Delay.TimeSpan | `Duration`, default 0 | R1 rename + R2 (emit 00:01:00 when unset) | 0 |
| Timer.Interval | `Interval` string, literal, required | R5 (literal TimeSpan → string) + R2 (00:01:00 when unset); mid-flow (not `canStartWorkflow`) → R6 | 0 |
| Cron.CronExpression | `Expression`, literal | R1 rename + R5; mid-flow → R6 | 0 |
| StartAt | — | R6 | 0 |

## Runtime

| Activity.member | Elsa 4 | Rule | JTest |
|---|---|---|---|
| Event.EventName | `EventName` | R1 | 1 |
| Event (the run's correlation id, kept with the wait) | `CorrelationId` | R7: reads the run's correlation id | 0 |
| Event.Result (payload) | `Payload` output (`Result` is the event name) | R1: carried to `Payload` (spec 258, #3107; was R4, amended 2026-10-20 with the maintainer) | 1 (captured → converts) |
| Event `canStartWorkflow` | `CanStartWorkflow`, default true | R2: emit the Elsa 3 value (default false) | 1 |
| PublishEvent.EventName, CorrelationId, IsLocalEvent | same | R1 | 1 |
| PublishEvent.Payload | `JsonElement?` | R5 (JSON) | 1 |
| DispatchWorkflow.WorkflowDefinitionId | required, pinned at publication | R5 (literal only) | 2 |
| DispatchWorkflow.CorrelationId, WaitForCompletion | same | R1 | 2 |
| DispatchWorkflow.Input | `Inputs` (JSON, child-declared keys) | R1 rename + R5 (JSON) | 2 |
| DispatchWorkflow.StartNewTrace, ChannelName | — | R3 (false / null) | 2 |
| DispatchWorkflow.Result | `Output` output (the child's named outputs) | R1: carried to `Output` whatever `WaitForCompletion` is (spec 1245 FR-006; was R4 captured → unconvertible, amended 2026-11-27: Elsa 4's `Result` output is removed) | 2 (1 captured → converts) |
| (Elsa 4) DispatchWorkflow.CancelChildOnParentCancellation | removed (spec 1245 FR-028) | nothing is emitted; a DispatchWorkflow, ExecuteWorkflow or BulkDispatchWorkflows that waits or may wait gets `ELS3-BEHAVIOUR-WAITED-CHILD-CANCELLED-WITH-PARENT` | 2 |
| DispatchWorkflow outcome `Done` | `Dispatched`, `Completed`, `Faulted` (ExecuteWorkflow: `Completed`, `Faulted`); `Cancelled` and `DispatchFailed` unmapped | R8 (spec 1245 FR-007, FR-009; was `Dispatched`, `Completed`, amended 2026-11-27: Elsa 3 continued on `Done` after a faulted child) | 2 |
| ExecuteWorkflow → DispatchWorkflow | `WaitForCompletion` literal `true`, whatever the Elsa 3 value | R7 rewrite (`ExecuteWorkflowAsDispatch`) + **W** (durable dispatch instead of an in-process call; unless the Elsa 3 value was literal true the warning adds that Elsa 4 waits for a child that suspends, where Elsa 3 continued); members as DispatchWorkflow. `Result` is carried to `Output` and every read of its variable is rewritten (spec 1245 FR-008, FR-010; amended 2026-11-27: was a default flip to `true`, but Elsa 3 ran an unset `WaitForCompletion` as `false`, and a captured `Result` was unconvertible) | 1 (Result captured → converts; target is an expression → unconvertible) |
| BulkDispatchWorkflows → BulkDispatchWorkflows (spec 1242) | structural activity, `Done` only | R1 + **W** `ELS3-BEHAVIOUR-BULK-DISPATCH-CAPPED` (cap 1,000, window 16) and `…-ITEM-INPUTS` | 2 |
| BulkDispatchWorkflows.Items | `Items` | R1; null → no binding; a non-null literal → R5 refused (Elsa 3 read it as text) | 2 |
| BulkDispatchWorkflows.WorkflowDefinitionId, CorrelationIdFunction, WaitForCompletion, Input, DefaultItemInputKey | the generated `Dispatch` child (`{id}.dispatch`): `WorkflowDefinitionId` (literal), `CorrelationId` (item read → `currentItem`), `WaitForCompletion` (missing → `true`), per-item `Inputs` (target-declared names) | R7 (rewrite `BulkDispatchChild`) | 2 |
| BulkDispatchWorkflows.StartNewTrace, ChannelName | — | R3 (false / null), checked by the rewrite | 2 |
| BulkDispatchWorkflows.ChildCompleted, ChildFaulted | slots `ChildCompleted`, `ChildFaulted`; dropped with a literal-false wait | R7 | 1 |
| BulkDispatchWorkflows outcomes `Completed`, `Canceled` | dropped where faithful, else `ELS3-ACTIVITY-BULK-DISPATCH-OUTCOME-ROUTE` | R8 | 1 |
| RunTask | — | R6 | 0 |

## JavaScript

| Activity.member | Elsa 4 | Rule | JTest |
|---|---|---|---|
| RunJavaScript.Script | `script` (sandbox sees `args` only) + `arguments` | R1 + R7 ([plan](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/236-elsa3-activity-map/plan.md) D-16): the literal body is rewritten in script mode. `getVariable`/`getInput`/`variables.x` become `arguments` entries read as `args.<name>`, and an Elsa 3 completion value becomes `return`. `setOutcome(s)` and other host calls → VF-IMP-005 (follow-up #2717). Superseded by spec 1208 (S-3), 2026-11: `setOutcome(s)` converts to `return complete(<value>, <pending selection>)` (spec 1208 FR-027) | 17 |
| RunJavaScript.PossibleOutcomes | `possibleOutcomes` | R1 + **W** (routing by return value; `setOutcomes` with several outcomes is refused by the rewriter). Superseded by spec 1208 (S-3), 2026-11: R1 only; Elsa 4 does not route by return value, literal `setOutcome` names join `possibleOutcomes`, and several outcomes are allowed | 17 |
| RunJavaScript outcome `Done` | `Done` | R8. Spec 1208 (S-3), 2026-11, FR-026: `Done` → `Done`, with or without possible outcomes; RunJavaScript has no `Unmatched` outcome. Was `Done` → `Unmatched` (spec 239), which never fired (#3295) | 16 connections |
| RunJavaScript.Result | `result` | R1 | 17 (9 captured) |

## Elsa 4 required members with no Elsa 3 source

A converted node must not leave a required Elsa 4 input unbound. These become unconvertible when the Elsa 3 node does
not supply them: SendHttpRequest.Url, HttpEndpoint.Path, Event.EventName, PublishEvent.EventName,
Cron.Expression, DispatchWorkflow.WorkflowDefinitionId, RunJavaScript.script (an empty string counts as unbound), and
every intrinsic input (`variable`+`value`, `name`+`value`, `value`, `outcome`). Timer.Interval and Finish.outcome are
covered by R2, and so is WriteLine.text (`""`, spec 248): a blank R2 default counts as bound.

## Null members (spec 267)

Added by [spec 267](https://github.com/elsa-workflows/elsa-foundation/blob/2e994579112fb01293ac4055591416990131a8bb/specs/267-elsa3-null-members/spec.md) (#3200). A JSON `null` member converts to what the Elsa 3
runtime ran the activity with: a null input property runs with the input's declared default, otherwise with its type's
default (`false`, `0`, `null`). Every R1 and R5 input records its conversion (`OnNull`); an R2 default flip, and an R5
rule with an Elsa 3 default, emit that default for a null as for an absent member, except where the rule records its own
(SendHttpRequest.ContentType, whose R2 default applies only when Content is bound). The coverage test fails on a gap.
R7 structure members, ports and custom properties keep their own handling, which reads a null as unset.

| Conversion | Members |
|---|---|
| Typed null (`Literal` holding null) | RunJavaScript.PossibleOutcomes; Fault.Message; HttpEndpoint.SupportedMethods, Policy, RequestTimeout, RequestSizeLimit; SendHttpRequest / FlowSendHttpRequest.Content; WriteHttpResponse.Content, ContentType; PublishEvent.CorrelationId, Payload; DispatchWorkflow / ExecuteWorkflow.CorrelationId, Input |
| No binding (Elsa 4's default is Elsa 3's value) | If / While / FlowDecision.Condition; For.Start, End; HttpEndpoint.Authorize; SendHttpRequest / FlowSendHttpRequest.Method; WriteHttpResponse.StatusCode; PublishEvent.IsLocalEvent; DispatchWorkflow.WaitForCompletion |
| Elsa 3's value | R2: For.OuterBoundInclusive `true` (3.6.3), Delay `00:01:00`, WriteLine `""`, Fault code / category / faultType; R5: Timer `00:01:00`; recorded: FlowSendHttpRequest.ExpectedStatusCodes `[200]`, Correlate.CorrelationId and SetName.Value `""` |
| `ELS3-ACTIVITY-NULL-UNCONVERTIBLE` | For.Step (ran as 0); ForEach.Items, SendHttpRequest / FlowSendHttpRequest.RequestHeaders, WriteHttpResponse.ResponseHeaders (faulted; a response headers literal holding null is no binding); SendHttpRequest / FlowSendHttpRequest.ContentType with Content bound (no body sent; a typed null otherwise); Cron.CronExpression (a disabled trigger); RunJavaScript.Script (ran nothing); HttpEndpoint.Path, SendHttpRequest / FlowSendHttpRequest.Url, Event / PublishEvent.EventName, DispatchWorkflow / ExecuteWorkflow.WorkflowDefinitionId, SetOutput.OutputName (required); SetVariable.Value, SetOutput.OutputValue (Elsa 4 cannot publish a null value, #3280; a bare JSON null only: a typed literal without a value sets null when the variable's type accepts null, below) |
| Literal `true` (spec 1245) | ExecuteWorkflow.WaitForCompletion: Elsa 3 ran a null as `false`; ExecuteWorkflow converts to a Dispatch that always waits (literal `true`), and `ELS3-BEHAVIOUR-EXECUTE-WORKFLOW-DURABLE` adds that Elsa 4 waits for a child that suspends (spec 1245 FR-008, amended 2026-11-27) |
| No binding, by rule | A null output (nothing captures it); a null member of an activity resolved by name (on an alias or a verbatim catalog key, with `ELS3-BEHAVIOUR-NULL-TAKES-ELSA4-DEFAULT` where the Elsa 4 input declares a default, #3293); R3 removed inputs and R6 restrictions, which already treat null as absent |

### Missing, blank and deliberate-null corrections (spec 267 follow-up)

The original table above applies to bare JSON null. For the named built-ins only, optional source-shape actions are
applied before normalization; generic custom-map contracts and the member-rule constructor are unchanged.

| Members | Missing/defaulted wrapper | Deliberate Literal-null / blank / explicit boundary |
|---|---|---|
| SendHttpRequest / FlowSendHttpRequest.ContentType | Refuse when Content may be non-null; retain no body for known-null Content | Null retains the no-body refusal. Blank refuses the selected 3.6 JSON writer's no-charset header versus the target's appended charset. Empty or unproven computed/referenced String Content refuses the target's body/header omission. |
| FlowSendHttpRequest.ExpectedStatusCodes | Emit `[200]` | Null/blank/empty list refuses incompatible Done-on-every-response versus target non-2xx Failed. Supported nonempty literal lists keep existing mapping. |
| For.OuterBoundInclusive | true (selected 3.6.3 semantics) | Literal null or blank emits false |
| Delay.TimeSpan | one minute | Literal null or blank emits explicit zero duration |
| Timer.Interval | one minute | Only positive literal intervals; null/blank/nonpositive/invalid values refuse |
| SendHttpRequest / FlowSendHttpRequest.Method | GET | Literal null uses GET; authored blanks refuse rather than normalize to GET |
| WriteHttpResponse.StatusCode | 200 | Literal null/zero/negative/invalid text and unproven computed ranges refuse; supported positive literals remain raw |
| Cron.CronExpression / RunJavaScript.Script | Refuse disabled/no-work conversion under the converted authoring contract | Blank/null retain member-specific refusal; no claim that the target script runtime lacks a blank-script path |
| Fault.Message | Accepted silent text difference | Retain existing treatment |

Defaulted wrappers are `{}`, typeName-only and a typed `expression:{}`; a resolved typed Literal whose value is
omitted is deliberate null. On every activity, a typed `Literal` (in any letter case) without a value converts to a literal holding null, whatever the JSON kind of its `typeName`: Elsa 3's `InputJsonConverter` checked only that one was there (#6320, widened by #6010), and never read a `memoryReference` (#6434). So a SetVariable whose value has a `typeName` of null or a number and no value sets null when the variable's type accepts null, as Elsa 3.6.3 did; for a type that does not, such as Boolean, it is refused `NULL-UNCONVERTIBLE` unless the converter's null policies give that type a default; before #6010 it was refused `REQUIRED-INPUT-UNBOUND`. A binding that holds an escaped half of a character outside the Basic Multilingual Plane stays as written, as Elsa 3 could not load it (#6679 tracks its diagnostics on activities other than ForEach). Unsupported metadata receives a member-specific refusal. Explicit collections and
literal `"null"` are authored values, never a general default trigger. See spec267 FR-011–FR-015 and research R-13 for
version differences and the bounded S-2 integration boundary.

## SetOutput in reusable workflows

Superseded by spec 1244 (FR-010). Elsa 3's `SetOutput` writes to the nearest ancestor that declares an output of that
name; inside a reusable workflow that is the workflow-as-activity itself. Elsa 4's graph Set Output binds to the
enclosing graph contract by name, so a `SetOutput` naming a declared output converts to the graph's own Set Output
(name matched case-insensitively, the declared output's exact name written), with no synthesized variable and no
`outputMappings`. One naming an undeclared output is refused with `ELS3-ACTIVITY-REUSABLE-UNDECLARED-OUTPUT`.

Elsa 3 reads an output nothing set as null. Collection import keeps that for a body whose root completes with Done
(a flowchart, sequence, parallel or loop): the body starts with one visible Set Output of null per declared output that
accepts null, and a later Set Output replaces it. The native question of absent outputs is #6280.

~~The direct-start wrapper (the reusable workflow's original identity) carries the graph activity's outputs into its
own workflow outputs: when the workflow declares outputs, the wrapper is a Sequence of the graph node and one
`set-output` per output that copies the graph node's output.~~ *(2026-11-29, Joey: no wrappers; running an activity
directly is #6325. A reusable imports as its graph activity only.)*

## Complete and End in reusable workflows

In Elsa 3, `Complete` inside a workflow-as-activity completes the composite with its outcomes, from any depth, and the
caller follows the matching ports. `End` completes it with `Done`. Elsa 4's `Complete` activity (spec 237) has the
same reach: it ends the nearest reusable activity from any depth, through loops and `Parallel`, and cancels the rest of
the body. It takes exactly one literal outcome, named by the boundary outcome's **reference key**.

The conversion, for a reusable workflow ([plan](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/236-elsa3-activity-map/plan.md) D-1 to D-7; [data model](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/236-elsa3-activity-map/data-model.md) §7a):

1. Each `Complete` with no outcome, or one literal outcome, and each `End` in the root flowchart (spec 239 FR-011),
   becomes one `Complete` node. The node's `outcome` is the key from the outcome key rule: `Done` → `done`, anything else verbatim.
2. The manifest is schema 2. Its `outcomeMappings` hold exactly `done → done`, so a body that ends without reaching a
   `Complete` still completes with `Done`, as in Elsa 3.
3. The contract outcomes are `Done` plus every outcome a `Complete` names. Contract names are the Elsa 3 strings
   verbatim, so caller ports keep their Elsa 3 names.
4. Unconvertible (`ELS3-ACTIVITY-UNSUPPORTED-MODE`):
   - several outcomes, because Elsa 4 completes with one;
   - an outcome set by an expression;
   - `"done"` used alongside `"Done"`.
5. Warnings:
   - `ELS3-BEHAVIOUR-OUTCOME-UNDECLARED`: a `Complete` names an outcome the definition did not declare. It is
     declared anyway, because Elsa 3 emitted it.
   - `ELS3-BEHAVIOUR-OUTCOME-UNREACHED`: a declared outcome that no `Complete` reaches is dropped from the contract,
     so it gets no caller port.

`Break` is unaffected: it still maps to `Break` (row above), and no `Complete`/`End` is lowered onto it.

## Nesting budget

Converted containers get native Elsa 4 structures, which nest children at different JSON depths, so the old flat
limit of 14 containers no longer holds. An activity node may sit at JSON level 58 at most (System.Text.Json's limit
is 64, and a node needs 6 levels for its bindings); the root node sits at level 2. Each Sequence or Flowchart adds 4
levels, each If, While, For or ForEach adds 3, and each Parallel or Switch adds 5. That allows 14 nested Sequences, 18
nested Ifs or loops, or 11 nested Parallels or Switches; mixed nesting adds up. A deeper node is
`ELS3-ACTIVITY-NESTING-TOO-DEEP`, and its message names the level reached. User-facing explanation:
`Extensions/Elsa3/src/Mapping/README.md`, "Nesting budget".
