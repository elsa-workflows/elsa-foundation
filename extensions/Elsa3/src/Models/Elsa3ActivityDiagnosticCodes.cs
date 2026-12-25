namespace Elsa3.Models;

/// <summary>
/// Stable codes the Elsa 3 activity conversion reports. <c>ELS3-ACTIVITY-*</c> codes are errors: the item is not
/// converted. <c>ELS3-BEHAVIOUR-*</c> codes are warnings: the item converts, but Elsa 4 behaves differently at run time
/// in a way the JSON cannot reveal. A code is never renamed or reused; spec 235 skips and reports items by code.
/// </summary>
public static class Elsa3ActivityDiagnosticCodes
{
    /// <summary>A literal has multiple possible exact target names or would overwrite a member after rewriting.</summary>
    public const string LiteralKeyAmbiguous = "ELS3-LITERAL-KEY-AMBIGUOUS";
    /// <summary>A literal key was rewritten to the target's exact JSON name.</summary>
    public const string LiteralKeyRewritten = "ELS3-LITERAL-KEY-REWRITTEN";
    /// <summary>A legacy date literal cannot establish an instant without a source interpretation or offset.</summary>
    public const string LiteralDateOffsetMissing = "ELS3-LITERAL-DATE-OFFSET-MISSING";
    /// <summary>A legacy date literal was given the configured source interpretation.</summary>
    public const string LiteralDateInterpreted = "ELS3-LITERAL-DATE-INTERPRETED";
    /// <summary>A converted date may show a different clock or date from the Elsa 3 host.</summary>
    public const string LiteralDateWallClock = "ELS3-LITERAL-DATE-WALL-CLOCK";

    /// <summary>Info: the null and undefined policies the converted workflow records (DefaultOnNull, UndefinedAsNull) or that it keeps Elsa 4's native rules.</summary>
    public const string NullPolicies = "ELS3-NULL-POLICIES";

    /// <summary>The node's type is not in the built-in map, not claimed by a replaced-type alias and not a catalog key.</summary>
    public const string UnmappedType = "ELS3-ACTIVITY-UNMAPPED-TYPE";

    /// <summary>Two activity definitions' highest versions claim to replace the same Elsa 3 type.</summary>
    public const string AmbiguousAlias = "ELS3-ACTIVITY-AMBIGUOUS-ALIAS";

    /// <summary>The activity, or this use of it, has no Elsa 4 counterpart.</summary>
    public const string NoCounterpart = "ELS3-ACTIVITY-NO-COUNTERPART";

    /// <summary>
    /// The workflow names an incident or activation strategy that is not an Elsa 3 built-in.
    /// The converter cannot carry it over: the author changes the definition in Elsa 3 and exports again (#6068).
    /// </summary>
    public const string WorkflowOptionUnsupported = "ELS3-ACTIVITY-WORKFLOW-OPTION-UNSUPPORTED";

    /// <summary>The target type key has no valid-SemVer version in the catalog.</summary>
    public const string VersionUnavailable = "ELS3-ACTIVITY-VERSION-UNAVAILABLE";

    /// <summary>The target activity version is in the catalog, but its structure facet cannot be read.</summary>
    public const string StructureUnreadable = "ELS3-ACTIVITY-STRUCTURE-UNREADABLE";

    /// <summary>A property is neither a mapped Elsa 3 member nor a declared Elsa 4 member.</summary>
    public const string UnknownMember = "ELS3-ACTIVITY-UNKNOWN-MEMBER";

    /// <summary>A captured member whose Elsa 4 counterpart has different semantics.</summary>
    public const string MemberSemanticsChanged = "ELS3-ACTIVITY-MEMBER-SEMANTICS-CHANGED";

    /// <summary>A value does not provably fit the narrower Elsa 4 contract.</summary>
    public const string ValueOutsideContract = "ELS3-ACTIVITY-VALUE-OUTSIDE-CONTRACT";

    /// <summary>SendHttpRequest.Authorization, or an Authorization entry in a fixed RequestHeaders map, holds a literal credential, which is not carried forward (spec 1250 FR-005).</summary>
    public const string HttpAuthorizationLiteral = "ELS3-ACTIVITY-HTTP-AUTHORIZATION-LITERAL";

    /// <summary>SendHttpRequest: the Elsa 3 host's HTTP time-out is not given, and Elsa 4's shorter one can change the outcome (#6341).</summary>
    public const string HttpTimeoutUnknown = "ELS3-ACTIVITY-HTTP-TIMEOUT-UNKNOWN";

    /// <summary>A variable's starting value cannot be converted to the variable's own type by Elsa 3's rule.</summary>
    public const string VariableValueUnconvertible = "ELS3-ACTIVITY-VARIABLE-VALUE-UNCONVERTIBLE";

    /// <summary>
    /// A member is null, and what Elsa 3 ran it with cannot be reproduced or represented in Elsa 4 (spec 267): Elsa 3
    /// hung, faulted, dropped data or rejected the activity, or Elsa 4 cannot publish the null.
    /// </summary>
    public const string NullUnconvertible = "ELS3-ACTIVITY-NULL-UNCONVERTIBLE";

    /// <summary>A captured output has no Elsa 4 counterpart and no exact projection.</summary>
    public const string OutputNotRepresentable = "ELS3-ACTIVITY-OUTPUT-NOT-REPRESENTABLE";

    /// <summary>An input with no Elsa 4 counterpart is bound to a non-default value or an expression.</summary>
    public const string RemovedInputBound = "ELS3-ACTIVITY-REMOVED-INPUT-BOUND";

    /// <summary>A required Elsa 4 input would stay unbound.</summary>
    public const string RequiredInputUnbound = "ELS3-ACTIVITY-REQUIRED-INPUT-UNBOUND";

    /// <summary>
    /// A mode or placement Elsa 4 cannot express: a mode set by an expression, a body-containing MatchAny Switch with incompatible control labels/outcomes, a misplaced Complete/End, an outcome set by an expression, several outcomes outside a reusable workflow, ….
    /// </summary>
    public const string UnsupportedMode = "ELS3-ACTIVITY-UNSUPPORTED-MODE";

    /// <summary>
    /// Retired 2026-10-19 (spec 247): never raised. Graph conversion (spec 239) converts Flowchart, FlowFork, FlowJoin and
    /// Start, and the map target that raised it is removed. Kept because a code is never removed or reused.
    /// </summary>
    public const string GraphConversionPending = "ELS3-ACTIVITY-GRAPH-CONVERSION-PENDING";

    /// <summary>Two activities of one flowchart share an id, so connections and Elsa 4 node ids cannot tell them apart.</summary>
    public const string GraphDuplicateNodeId = "ELS3-ACTIVITY-GRAPH-DUPLICATE-NODE-ID";

    /// <summary>A connection names a node that is not a child of its flowchart, or a container that is not a flowchart has connections.</summary>
    public const string GraphConnectionInvalid = "ELS3-ACTIVITY-GRAPH-CONNECTION-INVALID";

    /// <summary>A connection's port is not mapped, and the Elsa 4 activity does not emit it.</summary>
    public const string GraphOutcomeUnmapped = "ELS3-ACTIVITY-GRAPH-OUTCOME-UNMAPPED";

    /// <summary>A FlowJoin Elsa 4 cannot express exactly: WaitAny with concurrent inbound paths that do not all wait on a straight way to the join, WaitAll with a path that may not run, or a mode set by expression.</summary>
    public const string GraphJoinUnsupported = "ELS3-ACTIVITY-GRAPH-JOIN-UNSUPPORTED";

    /// <summary>A loop (back connection) that Elsa 4's flowchart refuses or would run differently.</summary>
    public const string GraphLoopUnsupported = "ELS3-ACTIVITY-GRAPH-LOOP-UNSUPPORTED";

    /// <summary>A Start activity or a FlowFork at the start leads to more than one node; an Elsa 4 flowchart starts at one.</summary>
    public const string GraphStartAmbiguous = "ELS3-ACTIVITY-GRAPH-START-AMBIGUOUS";

    /// <summary>
    /// A start trigger sits where an Elsa 4 run cannot begin: a flowchart child with an inbound connection that is not the
    /// start node (spec 238's start-path rule, which refuses it at publish).
    /// </summary>
    public const string GraphStartTriggerMisplaced = "ELS3-ACTIVITY-GRAPH-START-TRIGGER-MISPLACED";

    /// <summary>
    /// A reusable workflow's body uses Finish, which in Elsa 3 ends the whole calling workflow from inside the activity.
    /// Elsa 4 does not carry that over: an activity's effect on its caller shows in the caller's graph through outcomes
    /// (spec 1244 FR-013).
    /// </summary>
    public const string ReusableFinishUnsupported = "ELS3-ACTIVITY-REUSABLE-FINISH-UNSUPPORTED";

    /// <summary>
    /// A reusable workflow's Set Output names an output the workflow does not declare. Elsa 4 writes only a declared
    /// activity output from a body, never the calling workflow's output (spec 1244 FR-010).
    /// </summary>
    public const string ReusableUndeclaredOutput = "ELS3-ACTIVITY-REUSABLE-UNDECLARED-OUTPUT";

    /// <summary>Activities nest deeper than the conversion supports.</summary>
    public const string NestingTooDeep = "ELS3-ACTIVITY-NESTING-TOO-DEEP";

    /// <summary>Two properties bind one input, or one property matches two inputs.</summary>
    public const string DuplicateInputBinding = "ELS3-ACTIVITY-DUPLICATE-INPUT-BINDING";

    /// <summary>
    /// A literal DispatchWorkflow/ExecuteWorkflow input map passes a name the target workflow does not declare: Elsa 3
    /// ignored it, Elsa 4 refuses it (#5808).
    /// </summary>
    public const string DispatchInputUndeclared = "ELS3-ACTIVITY-DISPATCH-INPUT-UNDECLARED";

    /// <summary>
    /// A BulkDispatchWorkflows target is neither in the same import nor already published in Elsa 4, so the converter
    /// cannot build the per-item inputs from its declared inputs (spec 1242 FR-016).
    /// </summary>
    public const string BulkDispatchTargetUnknown = "ELS3-ACTIVITY-BULK-DISPATCH-TARGET-UNKNOWN";

    /// <summary>
    /// A BulkDispatchWorkflows <c>Completed</c> or <c>Canceled</c> connection has no faithful Elsa 4 meaning: the Elsa 4
    /// activity completes with <c>Done</c> only (spec 1242 FR-017).
    /// </summary>
    public const string BulkDispatchOutcomeRoute = "ELS3-ACTIVITY-BULK-DISPATCH-OUTCOME-ROUTE";

    /// <summary>
    /// A BulkDispatchWorkflows branch reads what Elsa 3 passed it about the child (the <c>ChildInstanceId</c> variable, or
    /// the input <c>WorkflowOutput</c>, <c>WorkflowInstanceId</c>, <c>WorkflowStatus</c> or <c>WorkflowSubStatus</c>),
    /// which an Elsa 4 branch does not get (spec 1242 FR-019).
    /// </summary>
    public const string BulkDispatchChildResultRead = "ELS3-ACTIVITY-BULK-DISPATCH-CHILD-RESULT-READ";

    /// <summary>Retired 2026-12-10, never raised: Elsa 3 answered 413 itself too unless the endpoint exposed the outcome, which is refused. Kept, never reused.</summary>
    public const string RequestSizeNoOutcome = "ELS3-BEHAVIOUR-REQUEST-SIZE-NO-OUTCOME";

    /// <summary>
    /// Retired 2026-11-29 (spec 1247 FR-012): HttpEndpoint.ParsedContent holds a form post's fields, so nothing raises it.
    /// Kept, never reused.
    /// </summary>
    public const string FormPostNotParsed = "ELS3-BEHAVIOUR-FORM-POST-NOT-PARSED";

    /// <summary>
    /// HttpEndpoint that takes files with a RequestSizeLimit or FileSizeLimit above Elsa 4's default inline bound (1 MiB):
    /// the limit is kept, and such uploads become that much durable workflow state (spec 1247 D7).
    /// </summary>
    public const string UploadAboveInline = "ELS3-BEHAVIOUR-UPLOAD-ABOVE-INLINE";

    /// <summary>
    /// DispatchWorkflow/ExecuteWorkflow input map bound to an expression or a captured value: Elsa 3 ignored names the
    /// target did not declare and matched names case-insensitively; Elsa 4 refuses both at run time (#5808).
    /// </summary>
    public const string DispatchInputNames = "ELS3-BEHAVIOUR-DISPATCH-INPUT-NAMES";

    /// <summary>
    /// DispatchWorkflow/ExecuteWorkflow whose workflow is chosen by an expression: it converts, Elsa 4 chooses the
    /// workflow and its version when the step runs, and nothing about it is checked at publication (spec 1255 FR-019).
    /// </summary>
    public const string DispatchTargetComputed = "ELS3-BEHAVIOUR-DISPATCH-TARGET-COMPUTED";

    /// <summary>
    /// BulkDispatchWorkflows whose workflow is chosen by an expression: each child is passed every member of its item,
    /// because the conversion cannot read the inputs the chosen workflow declares (spec 1255 FR-021).
    /// </summary>
    public const string BulkDispatchTargetComputed = "ELS3-BEHAVIOUR-BULK-DISPATCH-TARGET-COMPUTED";

    /// <summary>
    /// SendHttpRequest.ParsedContent captured into an Object variable as ResponseBody parsed as JSON: an empty or non-JSON
    /// response faults where Elsa 3 gave null, text or a file, and JSON under a non-JSON content type is parsed (spec 1250).
    /// </summary>
    public const string HttpParsedContentJson = "ELS3-BEHAVIOUR-HTTP-PARSED-CONTENT-JSON";

    /// <summary>
    /// SendHttpRequest.ParsedContent captured into a String variable as ResponseBody, the body as text: Elsa 3 stored
    /// null for an empty body and a file for a content type that is not JSON, XML, text/plain or text/html, and read
    /// the bytes as UTF-8 whatever charset the answer named.
    /// </summary>
    public const string HttpParsedContentText = "ELS3-BEHAVIOUR-HTTP-PARSED-CONTENT-TEXT";

    /// <summary>
    /// SendHttpRequest Content computed by JavaScript with a text or XML content type: a string is sent as is; any other
    /// value faults the step at run time, where Elsa 3 sent its .NET text or XML (spec 1250 FR-011a).
    /// </summary>
    public const string HttpContentTextOnly = "ELS3-BEHAVIOUR-HTTP-CONTENT-TEXT-ONLY";

    /// <summary>Retired 2026-12-10, never raised: Elsa 3 read the While condition again after every pass too. Kept, never reused.</summary>
    public const string WhilePersistedCondition = "ELS3-BEHAVIOUR-WHILE-PERSISTED-CONDITION";

    /// <summary>For.Step 0 faults in Elsa 4.</summary>
    public const string ForZeroStepFaults = "ELS3-BEHAVIOUR-FOR-ZERO-STEP-FAULTS";

    /// <summary>Break does not leave a branch of a Parallel or Fork, or a pass of a ParallelForEach, in Elsa 4.</summary>
    public const string BreakStopsAtParallel = "ELS3-BEHAVIOUR-BREAK-STOPS-AT-PARALLEL";

    /// <summary>A WaitAny Fork has a branch that may finish without waiting. Elsa 3 cancelled only waiting branches and still ran one whose turn had not come; Elsa 4 cancels both.</summary>
    public const string ForkWaitAnyCancellation = "ELS3-BEHAVIOUR-FORK-WAIT-ANY-CANCELLATION";

    /// <summary>An activity from another module had <c>runAsynchronously</c> on; its Elsa 4 class decides that (#7173).</summary>
    public const string RunAsynchronouslyNotCarried = "ELS3-BEHAVIOUR-RUN-ASYNCHRONOUSLY-NOT-CARRIED";

    /// <summary>ExecuteWorkflow becomes a durable dispatch instead of an in-process call.</summary>
    public const string ExecuteWorkflowDurable = "ELS3-BEHAVIOUR-EXECUTE-WORKFLOW-DURABLE";

    /// <summary>
    /// A child a workflow waits for is cancelled when the waiting workflow is cancelled; Elsa 3 left it running
    /// (spec 1245 FR-028). Not raised for a node that certainly does not wait.
    /// </summary>
    public const string WaitedChildCancelledWithParent = "ELS3-BEHAVIOUR-WAITED-CHILD-CANCELLED-WITH-PARENT";

    /// <summary>
    /// A null member of an alias or a verbatim catalog key gets the Elsa 4 input's default; Elsa 3 ran it with its own
    /// activity's default, which the conversion cannot see (#3293).
    /// </summary>
    public const string NullTakesElsa4Default = "ELS3-BEHAVIOUR-NULL-TAKES-ELSA4-DEFAULT";

    /// <summary>A reusable workflow's Complete names an outcome the definition does not declare; it is declared anyway.</summary>
    public const string OutcomeUndeclared = "ELS3-BEHAVIOUR-OUTCOME-UNDECLARED";

    /// <summary>A reusable workflow's declared outcome is reached by no Complete; it is dropped from the contract.</summary>
    public const string OutcomeUnreached = "ELS3-BEHAVIOUR-OUTCOME-UNREACHED";

    /// <summary>
    /// WriteHttpResponse: an object body with a JSON content type Elsa 3 did not match exactly (letter case, a parameter,
    /// a <c>+json</c> type). Elsa 3 sent the value's type name; Elsa 4 sends the JSON.
    /// </summary>
    public const string HttpResponseJsonVariant = "ELS3-BEHAVIOUR-HTTP-RESPONSE-JSON-VARIANT";

    /// <summary>
    /// Log (spec 1254 FR-016): Elsa 3 queued the entry for the host's default log sinks and added the definition's id,
    /// version id and version; Elsa 4 writes it to the host's own logging under the step's category, with the workflow
    /// instance id only.
    /// </summary>
    public const string LogDestination = "ELS3-BEHAVIOUR-LOG-DESTINATION";

    /// <summary>
    /// Log (spec 1254 FR-017): Elsa 3 filled the message's placeholders by position, an object's members as name/value
    /// pairs; Elsa 4 fills an object's values by placeholder name.
    /// </summary>
    public const string LogArgumentsByName = "ELS3-BEHAVIOUR-LOG-ARGUMENTS-BY-NAME";

    /// <summary>A connection Elsa 3 never follows (leaving Complete, End or Break, a FlowFork port outside its branches, or a port that differs only in letter case from an Elsa 3 outcome the activity map names or a FlowSwitch case label) is removed.</summary>
    public const string DeadConnectionRemoved = "ELS3-BEHAVIOUR-DEAD-CONNECTION-REMOVED";

    /// <summary>
    /// BulkDispatchWorkflows: only declared inputs are passed, a child-declared <c>ParentInstanceId</c> is no longer filled,
    /// <c>ChildFaulted</c> also runs for cancelled and undispatchable children, a child without a correlation function
    /// inherits the parent's correlation id, and an expression wait is evaluated once per pass (spec 1242 FR-016).
    /// </summary>
    public const string BulkDispatchItemInputs = "ELS3-BEHAVIOUR-BULK-DISPATCH-ITEM-INPUTS";

    /// <summary>
    /// BulkDispatchWorkflows: more than 1,000 items fault in Elsa 4, and at most 16 passes are open at once, where Elsa 3
    /// dispatched every child at once (spec 1242 FR-020).
    /// </summary>
    public const string BulkDispatchCapped = "ELS3-BEHAVIOUR-BULK-DISPATCH-CAPPED";

    /// <summary>
    /// BulkDispatchWorkflows: a converted branch writes a variable declared outside the bulk node. Elsa 3 ran the branches
    /// one at a time; Elsa 4 runs them concurrently, so a shared value can lose updates (spec 1242 FR-020a).
    /// </summary>
    public const string BulkDispatchOuterWrite = "ELS3-BEHAVIOUR-BULK-DISPATCH-OUTER-WRITE";

    /// <summary>
    /// ParallelForEach: more than 1,000 items fault in Elsa 4, and at most 16 passes run at once, where Elsa 3 started a
    /// pass for every item at once (#5832).
    /// </summary>
    public const string ParallelForEachBounded = "ELS3-BEHAVIOUR-PARALLEL-FOREACH-BOUNDED";

    /// <summary>ParallelForEach without a body: Elsa 3 never completed it, Elsa 4 completes it at once (#5832).</summary>
    public const string ParallelForEachNoBody = "ELS3-BEHAVIOUR-PARALLEL-FOREACH-NO-BODY";

    /// <summary>
    /// Switch / FlowSwitch: the mode is a JavaScript expression. With cases, the one Elsa 4 Switch runs as MatchAny and each
    /// case's condition evaluates the mode and every case condition, so they are read once per case; an unknown mode faults
    /// the switch. With no cases the mode decides nothing and is no longer evaluated (spec 1246).
    /// </summary>
    public const string SwitchModeAtRunTime = "ELS3-BEHAVIOUR-SWITCH-MODE-AT-RUN-TIME";

    /// <summary>
    /// A script computes the outcome of a reusable workflow. Elsa 3 followed no connection for a value that names no declared
    /// outcome; Elsa 4 faults the workflow (#6290).
    /// </summary>
    public const string ComputedOutcomeUndeclared = "ELS3-BEHAVIOUR-COMPUTED-OUTCOME-UNDECLARED";

    /// <summary>
    /// The workflow, or an activity, names an Elsa 3 commit strategy. Elsa 4 has none: the run saves its state as the workflow's persistence
    /// mode decides (#6068, #6690).
    /// </summary>
    public const string CommitStrategyNotCarried = "ELS3-BEHAVIOUR-COMMIT-STRATEGY-NOT-CARRIED";

    /// <summary>
    /// The workflow has an activation strategy. In Elsa 4 it also limits the runs that another workflow dispatches. One that looks at the
    /// correlation id refuses a start without one, and Correlation only sees runs of workflows that use it too.
    /// </summary>
    public const string ActivationStrategyLimitsDiffer = "ELS3-BEHAVIOUR-ACTIVATION-STRATEGY-LIMITS-DIFFER";

    /// <summary>The workflow, or an activity, chooses which values the Elsa 3 log keeps. Elsa 4 records none until someone turns it on (#6793).</summary>
    public const string LogPersistenceNotCarried = "ELS3-BEHAVIOUR-LOG-PERSISTENCE-NOT-CARRIED";

    /// <summary>
    /// A reusable workflow whose consuming workflows Elsa 3 moved to its newest version on every publish. Elsa 4 keeps a
    /// published workflow on the activity version it was published with (#6068).
    /// </summary>
    public const string ConsumersPinned = "ELS3-BEHAVIOUR-CONSUMERS-PINNED";
}
