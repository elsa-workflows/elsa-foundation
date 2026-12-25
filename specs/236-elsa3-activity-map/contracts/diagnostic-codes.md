# Contract: diagnostic codes (spec 236)

Public constants in `Elsa3.Models.Elsa3ActivityDiagnosticCodes`. The string values are a stable contract: spec 235
skips and reports by code, so a code is never renamed or reused. Each diagnostic carries:

- definition id and version;
- node id;
- JSON path;
- property (where relevant);
- Elsa 3 type;
- guidance (`Elsa3MigrationDiagnostic`).

## Errors: the item is unconvertible

| Constant | Code | Raised when | FR |
|---|---|---|---|
| `UnmappedType` | `ELS3-ACTIVITY-UNMAPPED-TYPE` | not in the map, not claimed by `ReplacesActivityType`, not a catalog key | FR-007 |
| `AmbiguousAlias` | `ELS3-ACTIVITY-AMBIGUOUS-ALIAS` | two definitions' highest versions claim the same Elsa 3 type | FR-009 |
| `NoCounterpart` | `ELS3-ACTIVITY-NO-COUNTERPART` | R6 activity (StateMachine, …; BulkDispatchWorkflows until spec 1242, ParallelForEach until #5832) or R6 use (mid-flow Timer/Cron, a SendHttpRequest port holding an activity) | FR-003 |
| `VersionUnavailable` | `ELS3-ACTIVITY-VERSION-UNAVAILABLE` | the target key has no valid-SemVer version in the catalog | FR-008 |
| `StructureUnreadable` | `ELS3-ACTIVITY-STRUCTURE-UNREADABLE` | the target version is in the catalog, but its structure facet cannot be read (added in review) | FR-008 |
| `UnknownMember` | `ELS3-ACTIVITY-UNKNOWN-MEMBER` | a property neither in the map nor a declared Elsa 4 member | FR-010 |
| `MemberSemanticsChanged` | `ELS3-ACTIVITY-MEMBER-SEMANTICS-CHANGED` | captured `SendHttpRequest.ParsedContent` into a workflow variable that is neither Object nor String, or into anything that is not a workflow variable (spec 1250) | FR-004 |
| `HttpAuthorizationLiteral` | `ELS3-ACTIVITY-HTTP-AUTHORIZATION-LITERAL` | SendHttpRequest.Authorization, or an Authorization entry in a fixed RequestHeaders map, holds a literal credential, not carried forward (spec 1250 FR-005) | FR-004 |
| `ValueOutsideContract` | `ELS3-ACTIVITY-VALUE-OUTSIDE-CONTRACT` | R5 value does not provably fit (non-literal where literal-only, non-string, non-JSON, literal credential, a computed SendHttpRequest.Authorization, an X-Api-Key, Cookie or Proxy-Authorization entry in a fixed RequestHeaders map) | FR-004 |
| `OutputNotRepresentable` | `ELS3-ACTIVITY-OUTPUT-NOT-REPRESENTABLE` | R4 output captured and no exact projection exists | FR-004 |
| `RemovedInputBound` | `ELS3-ACTIVITY-REMOVED-INPUT-BOUND` | R3 input absent in Elsa 4 but bound to a non-default value or an expression | FR-004 |
| `RequiredInputUnbound` | `ELS3-ACTIVITY-REQUIRED-INPUT-UNBOUND` | a required Elsa 4 input would stay unbound | FR-004c |
| `UnsupportedMode` | `ELS3-ACTIVITY-UNSUPPORTED-MODE` | Switch/FlowSwitch mode that is an unknown literal, an expression in a language other than JavaScript, or JavaScript whose value cannot be read (spec 1246; MatchAny converts since spec 1208, a JavaScript mode since spec 1246); End/Complete in a plain workflow outside the root flowchart; Complete with several outcomes or an expression outcome; `"done"` alongside `"Done"` in a reusable workflow | FR-004a, FR-004e |
| `GraphConversionPending` | `ELS3-ACTIVITY-GRAPH-CONVERSION-PENDING` | **Retired** 2026-10-19 (spec 247): never raised. Spec 239 converts Flowchart, FlowFork, FlowJoin and Start (its codes: [spec 239 contract](../../239-elsa3-flowchart-connections/contracts/diagnostic-codes.md)), and spec 247 removed the map target that raised it. Kept, never reused | FR-001, FR-006 |
| `NestingTooDeep` | `ELS3-ACTIVITY-NESTING-TOO-DEEP` | deeper than `MaxNestingDepth` (formerly `ArgumentException`) | FR-012 |
| `DuplicateInputBinding` | `ELS3-ACTIVITY-DUPLICATE-INPUT-BINDING` | two properties bind one input, or one property matches two (formerly `ArgumentException`) | FR-012 |
| `DispatchInputUndeclared` | `ELS3-ACTIVITY-DISPATCH-INPUT-UNDECLARED` | a literal DispatchWorkflow/ExecuteWorkflow input map passes a name the target workflow in the same import does not declare: Elsa 3 ignored it, Elsa 4 refuses it. A key in another letter case is spelled as declared (`ELS3-LITERAL-KEY-REWRITTEN`, info) (#5808) | - |
| `BulkDispatchTargetUnknown` | `ELS3-ACTIVITY-BULK-DISPATCH-TARGET-UNKNOWN` | a BulkDispatchWorkflows target is neither in the same import nor published in Elsa 4, so its declared inputs are unknown | spec 1242 FR-016 |
| `BulkDispatchOutcomeRoute` | `ELS3-ACTIVITY-BULK-DISPATCH-OUTCOME-ROUTE` | a BulkDispatchWorkflows `Completed` or `Canceled` connection with no faithful Elsa 4 meaning, or one into a WaitAll join | spec 1242 FR-017 |
| `BulkDispatchChildResultRead` | `ELS3-ACTIVITY-BULK-DISPATCH-CHILD-RESULT-READ` | a BulkDispatchWorkflows branch reads `ChildInstanceId`, `WorkflowOutput`, `WorkflowInstanceId`, `WorkflowStatus` or `WorkflowSubStatus` | spec 1242 FR-019 |
| `HttpTimeoutUnknown` | `ELS3-ACTIVITY-HTTP-TIMEOUT-UNKNOWN` | a SendHttpRequest or FlowSendHttpRequest, when the converter was not given the Elsa 3 server's HTTP time-out (`SourceHttpTimeout`, `--source-http-timeout`), which no export holds | #6341 |
| `WorkflowOptionUnsupported` | `ELS3-ACTIVITY-WORKFLOW-OPTION-UNSUPPORTED` | the workflow's `options.incidentStrategyType` names a strategy other than Elsa 3's `FaultStrategy` or `ContinueWithIncidentsStrategy`, or its `options.activationStrategyType` one that is not an Elsa 3 built-in; not read on a reusable workflow, which converts to an activity | FR-021 |

## Warnings: the item converts (W)

| Constant | Code | Activity / member |
|---|---|---|
| `FormPostNotParsed` | `ELS3-BEHAVIOUR-FORM-POST-NOT-PARSED` | **Retired** 2026-11-29 (spec 1247 FR-012): never raised. HttpEndpoint.ParsedContent holds a form post's fields. Kept, never reused |
| `RequestSizeNoOutcome` | `ELS3-BEHAVIOUR-REQUEST-SIZE-NO-OUTCOME` | **Retired** 2026-12-10 (Joey: a warning only where Elsa 4 can differ): never raised. Elsa 3 answered 413 itself too, unless the endpoint exposed the outcome, and that is refused. Kept, never reused |
| `UploadAboveInline` | `ELS3-BEHAVIOUR-UPLOAD-ABOVE-INLINE` | HttpEndpoint.RequestSizeLimit / FileSizeLimit above 1 MiB on an endpoint that takes files (spec 1247 D7) |
| `DispatchInputNames` | `ELS3-BEHAVIOUR-DISPATCH-INPUT-NAMES` | DispatchWorkflow/ExecuteWorkflow input map bound to an expression or captured value: Elsa 4 refuses at run time a name the target does not declare or spells in another letter case; Elsa 3 ignored the first and matched the second (#5808) |
| `HttpParsedContentJson` | `ELS3-BEHAVIOUR-HTTP-PARSED-CONTENT-JSON` | SendHttpRequest.ParsedContent captured into an Object variable as ResponseBody parsed as JSON: an empty or non-JSON body faults, and JSON under a non-JSON content type is parsed (spec 1250 FR-014) |
| `HttpParsedContentText` | `ELS3-BEHAVIOUR-HTTP-PARSED-CONTENT-TEXT` | SendHttpRequest.ParsedContent captured into a String variable as ResponseBody, the body as text: Elsa 3 stored null for an empty body and a file for a content type that is not JSON, XML, text/plain or text/html, and read the bytes as UTF-8 whatever charset the answer named, where Elsa 4 reads the named charset and fails the activity when the host does not know it (spec 1250 FR-015, 2026-12-07) |
| `HttpContentTextOnly` | `ELS3-BEHAVIOUR-HTTP-CONTENT-TEXT-ONLY` | SendHttpRequest.Content computed by JavaScript with a text or XML content type: a string is sent as is, any other value faults the step at run time where Elsa 3 sent its .NET text or XML (spec 1250 FR-011a) |
| `WhilePersistedCondition` | `ELS3-BEHAVIOUR-WHILE-PERSISTED-CONDITION` | **Retired** 2026-12-10 (Joey: a warning only where Elsa 4 can differ): never raised. Elsa 3 read the condition again after every pass too. Kept, never reused |
| `ForZeroStepFaults` | `ELS3-BEHAVIOUR-FOR-ZERO-STEP-FAULTS` | For.Step that is literally 0 or given by an expression: Elsa 4 fails the For on 0, Elsa 3 repeated the first pass for ever. Not raised for a literal number other than 0 (2026-12-10) |
| `BreakStopsAtParallel` | `ELS3-BEHAVIOUR-BREAK-STOPS-AT-PARALLEL` | Break inside Parallel/Fork branches: Elsa 4 ends that branch only; Elsa 3 ended the Fork and left the loop around it. Break inside a ParallelForEach body: Elsa 4 ends that pass only (#5832). Not raised when a loop inside the branch or pass takes the Break |
| `ParallelForEachBounded` | `ELS3-BEHAVIOUR-PARALLEL-FOREACH-BOUNDED` | every ParallelForEach: more than 1,000 items fault, at most 16 passes run at once (#5832) |
| `ParallelForEachNoBody` | `ELS3-BEHAVIOUR-PARALLEL-FOREACH-NO-BODY` | a ParallelForEach without a body: Elsa 3 never completed it, Elsa 4 completes it at once (#5832) |
| `ForkWaitAnyCancellation` | `ELS3-BEHAVIOUR-FORK-WAIT-ANY-CANCELLATION` | Raised for a WaitAny Fork with a branch that may finish without waiting, beside another that does wait or is not one immediate activity. Elsa 3.6.3 cancelled only branches that were already waiting and still ran one whose turn had not come; Elsa 4 cancels both. Retired 2026-12-10, in use again since 2026-12-24 |
| `RunAsynchronouslyNotCarried` | `ELS3-BEHAVIOUR-RUN-ASYNCHRONOUSLY-NOT-CARRIED` | An activity from another module (alias or catalog key) with `customProperties.runAsynchronously` on: its Elsa 4 class decides whether it runs in the background (#7173) |
| `ExecuteWorkflowDurable` | `ELS3-BEHAVIOUR-EXECUTE-WORKFLOW-DURABLE` | ExecuteWorkflow |
| `WaitedChildCancelledWithParent` | `ELS3-BEHAVIOUR-WAITED-CHILD-CANCELLED-WITH-PARENT` | every ExecuteWorkflow, and a DispatchWorkflow or BulkDispatchWorkflows that waits or may wait (not one whose wait is literally off): the child is cancelled with the waiting workflow (spec 1245 FR-028) |
| `BulkDispatchItemInputs` | `ELS3-BEHAVIOUR-BULK-DISPATCH-ITEM-INPUTS` | every BulkDispatchWorkflows: only declared inputs, no `ParentInstanceId`, `ChildFaulted` also for cancelled and undispatchable children, an inherited correlation id without a function, a per-item wait (spec 1242 FR-016) |
| `BulkDispatchCapped` | `ELS3-BEHAVIOUR-BULK-DISPATCH-CAPPED` | every BulkDispatchWorkflows: more than 1,000 items fault, at most 16 passes open at once (spec 1242 FR-020) |
| `BulkDispatchOuterWrite` | `ELS3-BEHAVIOUR-BULK-DISPATCH-OUTER-WRITE` | a BulkDispatchWorkflows branch writes a variable declared outside the bulk node; branches now run concurrently (spec 1242 FR-020a) |
| `SwitchModeAtRunTime` | `ELS3-BEHAVIOUR-SWITCH-MODE-AT-RUN-TIME` | Switch/FlowSwitch.Mode bound to JavaScript: one MatchAny Switch whose case conditions read the mode, so the mode and every case condition are read once per case; an unknown mode faults; with no cases the mode is not evaluated (spec 1246) |
| `LogDestination` | `ELS3-BEHAVIOUR-LOG-DESTINATION` | every Log: Elsa 3 queued the entry for the host's default sinks and added the definition's id, version id and version; Elsa 4 writes during the step to the host's logging by category, with the workflow instance id only (spec 1254 FR-016) |
| `LogArgumentsByName` | `ELS3-BEHAVIOUR-LOG-ARGUMENTS-BY-NAME` | Log.Arguments bound: Elsa 3 filled placeholders by position and wrote an object's members as name/value pairs; Elsa 4 fills an object's values by placeholder name (spec 1254 FR-017) |
| `ScriptOutcomeRouting` | `ELS3-BEHAVIOUR-SCRIPT-OUTCOME-ROUTING` | RunJavaScript.PossibleOutcomes. Removed by spec 1208 (S-3), 2026-11: RunJavaScript no longer routes by return value |
| `OutcomeUndeclared` | `ELS3-BEHAVIOUR-OUTCOME-UNDECLARED` | Complete in a reusable workflow names an outcome the definition's `Outcomes` does not declare; it is declared in the contract |
| `OutcomeUnreached` | `ELS3-BEHAVIOUR-OUTCOME-UNREACHED` | a reusable workflow's declared outcome (other than `Done`) that no Complete reaches; dropped from the contract, so callers get no port for it |
| `ActivationStrategyLimitsDiffer` | `ELS3-BEHAVIOUR-ACTIVATION-STRATEGY-LIMITS-DIFFER` | the workflow's `options.activationStrategyType` is Singleton, Correlated singleton or Correlation: Elsa 4 also applies it to runs that another workflow dispatches; the last two refuse a start without a correlation id and compare the id a run started with, not one it was given later, and Correlation only sees runs of workflows that use it too |
| `CommitStrategyNotCarried` | `ELS3-BEHAVIOUR-COMMIT-STRATEGY-NOT-CARRIED` | the workflow's `options.commitStrategyName`: Elsa 4 has no commit strategies, and the run saves its state as the workflow's persistence mode decides; `Durable` saves after every activity. Not read on a reusable workflow, which converts to an activity (FR-021, #6068) |
| `LogPersistenceNotCarried` | `ELS3-BEHAVIOUR-LOG-PERSISTENCE-NOT-CARRIED` | `customProperties.logPersistenceConfig` or `logPersistenceMode` of the workflow or an activity sets anything but `Inherit`: Elsa 4 records no values of a published workflow until someone turns it on (#6793) |
| `ConsumersPinned` | `ELS3-BEHAVIOUR-CONSUMERS-PINNED` | a reusable workflow with `options.usableAsActivity` and `options.autoUpdateConsumingWorkflows`: Elsa 3 moved its consuming workflows to its newest version on publish, and Elsa 4 keeps a published workflow on the activity version it was published with (#6068) |

`BoundaryOutcomeUnsupported` (`ELS3-ACTIVITY-BOUNDARY-OUTCOME-UNSUPPORTED`) was reserved while #2750 was open. It was
never released, so it is removed rather than retired (plan D-10). `AuthHeaderUnvalidated` and `HttpAuthorizationUseConnection` were
removed for the same reason when #6339 refused every Authorization.

The coverage test asserts that every `BehaviourWarning` the map declares is one of these constants, and that every
constant is used by at least one map entry.
