using Elsa3.Mapping.Resolution;
using static Elsa3.Models.Elsa3ActivityDiagnosticCodes;

namespace Elsa3.Mapping.ActivityMap;

/// <summary>
/// The table. Each section mirrors a section of <c>specs/236-elsa3-activity-map/member-map.md</c>; member names are the
/// Elsa 3 C# member names (JSON is camelCase and matched case-insensitively), keys are the exact Elsa 4 keys.
/// </summary>
internal sealed partial class Elsa3BuiltInActivityMap
{
    private const string If = "Elsa.If";
    private const string Switch = "Elsa.Switch";
    private const string For = "Elsa.For";
    private const string ForEach = "Elsa.ForEach";
    private const string ParallelForEach = "Elsa.ParallelForEach";
    private const string While = "Elsa.While";
    private const string Parallel = "Elsa.Parallel";
    private const string Sequence = "Elsa.Sequence";
    private const string Flowchart = "Elsa.Flowchart";
    private const string DispatchWorkflow = "Elsa.DispatchWorkflow";
    internal const string BulkDispatchWorkflows = "Elsa.BulkDispatchWorkflows";
    private const string RunJavaScript = "Elsa.RunJavaScript";

    private static IEnumerable<Elsa3ActivityMapEntry> BuildEntries() =>
        ControlFlow()
            .Concat(FlowModel())
            .Concat(PrimitivesAndIntrinsics())
            .Concat(HttpActivities())
            .Concat(SchedulingActivities())
            .Concat(RuntimeActivities())
            .Concat(JavaScript());

    private static IEnumerable<Elsa3ActivityMapEntry> ControlFlow() =>
    [
        Catalog("If", If,
            [Carry("Condition", "Condition") with { OnNull = NullUnbound }, Slot("Then", "If.Then"), Slot("Else", "If.Else"), Lost("Result")],
            [Outcome("Done", "True", "False")]),
        Catalog("While", While,
            [Carry("Condition", "Condition") with { OnNull = NullUnbound }, Slot("Body", "While.Body")]),
        Catalog("For", For,
            [
                Carry("Start", "Start") with { OnNull = NullUnbound },
                Carry("End", "End") with { OnNull = NullUnbound },
                Carry("Step", "Step", ForZeroStepFaults) with { OnNull = NullRefused("Elsa 3 ran the loop with a step of 0, so the counter never moved and the loop repeated its first pass. Elsa 4 fails a For with a step of 0.") },
                DefaultFlip("OuterBoundInclusive", "EndInclusive", "true") with { OnLiteralNull = NullEmits("false"), OnBlank = NullEmits("false") },
                Slot("Body", "For.Body"),
                Lost("CurrentValue")
            ],
            rewrite: Elsa3NodeRewriteKind.LoopVariableReferences),
        Catalog("ForEach", ForEach,
            [Narrow("Items", "Collection", Elsa3ValueContract.ForEachCollection) with { OnNull = NullRefused("Elsa 3 stops this activity with an error (a fault) when the collection to loop over is null.") }, Slot("Body", "ForEach.Body"), Lost("CurrentValue")],
            rewrite: Elsa3NodeRewriteKind.LoopVariableReferences),
        Catalog("ParallelForEach", ParallelForEach,
            [Narrow("Items", "Collection", Elsa3ValueContract.ParallelForEachCollection) with { OnNull = NullUnbound }, Slot("Body", "ParallelForEach.Body")],
            warnings: [ParallelForEachBounded, ParallelForEachNoBody]),
        Catalog("Sequence", Sequence,
            [Slot("Activities", "Sequence.Activities"), Structure("Variables")]),
        Catalog("Parallel", Parallel,
            [Slot("Activities", "Parallel.Branch"), Removed("Variables", kind: Elsa3MemberKind.Property)],
            rewrite: Elsa3NodeRewriteKind.ParallelBranchNames),
        Catalog("Fork", Parallel,
            [Slot("Branches", "Parallel.Branch"), Structure("JoinMode", Elsa3MemberKind.Input)],
            rewrite: Elsa3NodeRewriteKind.ParallelBranchNames),
        Catalog("Switch", Switch,
            [Structure("Cases"), Slot("Default", "Switch.Default"), Structure("Mode", Elsa3MemberKind.Input), Lost("Output")],
            [Outcome("Done", "{match}", "Default")],
            Elsa3NodeRewriteKind.SwitchValueSynthesis),
        // Connections and the start node are converted by the graph pass (spec 239), not by member rules.
        Catalog("Flowchart", Flowchart,
            [Slot("Activities", "Flowchart.Activities"), Structure("Variables"), Graph("Connections"), Graph("Start", Elsa3MemberKind.Port)]),
        Catalog("Break", "Elsa.Break", [], [], null, BreakStopsAtParallel),
    ];

    private static IEnumerable<Elsa3ActivityMapEntry> FlowModel() =>
    [
        Catalog("FlowDecision", If,
            [Carry("Condition", "Condition") with { OnNull = NullUnbound }],
            [Outcome("True", "True"), Outcome("False", "False")]),
        Catalog("FlowSwitch", Switch,
            [Structure("Cases"), Structure("Mode", Elsa3MemberKind.Input)],
            [Outcome("Default", "Default")],
            Elsa3NodeRewriteKind.SwitchValueSynthesis),
        // Elsa 4 needs no node for these (spec 239 G-2): fan-out connections, an implicit join, the start node id.
        GraphConstruct("FlowFork", Elsa3GraphConstructKind.Fork, Structure("Branches", Elsa3MemberKind.Input)),
        GraphConstruct("FlowJoin", Elsa3GraphConstructKind.Join, Structure("Mode", Elsa3MemberKind.Input)),
        GraphConstruct("Start", Elsa3GraphConstructKind.Start),
    ];

    private static IEnumerable<Elsa3ActivityMapEntry> PrimitivesAndIntrinsics() =>
    [
        Catalog("WriteLine", "Elsa.WriteLine", [DefaultFlip("Text", "text", "")]),
        NoCounterpart("ReadLine", "an Elsa 4 host has no console to read a line from. Let the workflow receive the text in an HTTP request or an event.",
            Lost("Result")),
        // Spec 1254: Elsa.Log of the Elsa.Logging module (elsa-extensions). Elsa 4 writes to the host's logging by
        // category and has no named sinks, so a step that names sinks is refused; unset, Elsa 3 used the host's defaults.
        Catalog("Log", "Elsa.Log",
            [
                // A null is not the unset default: Elsa 3 faulted the step on a null message ("Message is required.")
                // and ran a null level as the type's first value, Trace.
                DefaultFlip("Message", "message", "") with { OnNull = NullRefused("Elsa 3 faults the step on a null message.") },
                DefaultFlip("Level", "level", "Information") with { OnNull = NullEmits("Trace") },
                DefaultFlip("Category", "category", "Process"),
                Narrow("Arguments", "arguments", Elsa3ValueContract.JsonOnly) with { BehaviourWarning = LogArgumentsByName, OnNull = NullAsNull },
                Carry("Attributes", "attributes") with { OnNull = NullAsNull },
                Removed("SinkNames")
            ],
            warnings: LogDestination),
        Catalog("Fault", "Elsa.Fault",
            [
                DefaultFlip("Code", "code", "0"),
                DefaultFlip("Category", "category", "General"),
                DefaultFlip("FaultType", "faultType", "System"),
                Carry("Message", "message") with { OnNull = NullAsNull }
            ]),
        Intrinsic("SetVariable", Elsa3IntrinsicContracts.Set,
            [Structure("Variable", Elsa3MemberKind.Input), Carry("Value", Elsa3IntrinsicContracts.ValueKey) with
                {
                    OnNull = NullAsNull
                }
            ],
            Elsa3NodeRewriteKind.VariableReference),
        Intrinsic("SetOutput", Elsa3IntrinsicContracts.SetOutput,
            [
                Narrow("OutputName", Elsa3IntrinsicContracts.NameKey, Elsa3ValueContract.LiteralOnly) with { OnNull = NullRequired },
                Carry("OutputValue", Elsa3IntrinsicContracts.ValueKey) with
                {
                    OnNull = NullAsNull
                }
            ],
            Elsa3NodeRewriteKind.ReusableOutputWrite),
        Intrinsic("Correlate", Elsa3IntrinsicContracts.SetCorrelationId,
            [Carry("CorrelationId", Elsa3IntrinsicContracts.ValueKey) with { OnNull = NullEmits("") }]),
        Intrinsic("SetName", Elsa3IntrinsicContracts.SetInstanceName,
            [Carry("Value", Elsa3IntrinsicContracts.ValueKey) with { OnNull = NullEmits("") }]),
        Intrinsic("Finish", Elsa3IntrinsicContracts.Finish,
            [Synthetic(Elsa3IntrinsicContracts.OutcomeKey, "Done")]),
        Intrinsic("Complete", Elsa3IntrinsicContracts.Finish,
            [Structure("Outcomes", Elsa3MemberKind.Input)],
            Elsa3NodeRewriteKind.TerminalPlacement),
        Intrinsic("End", Elsa3IntrinsicContracts.Finish, [], Elsa3NodeRewriteKind.TerminalPlacement),
        NoCounterpart("Inline", "inline .NET code does not run in Elsa 4."),
        NoCounterpart("DynamicActivity", "a dynamic activity runs code that the Elsa 3 host supplies, and the exported workflow does not hold that code."),
        NoCounterpart("NotFoundActivity", "Elsa 3 itself could not find this activity's type and put this placeholder in its place, so the export does not say what the activity did."),
        NoCounterpart("StateMachine", "Elsa 4 has no state machine."),
        NoCounterpart("Workflow", "it uses another workflow as an activity. Such a use converts only in the import for reusable workflows, which converts that workflow together with this one."),
        NoCounterpart("CompositeWithResult", "it uses another workflow as an activity that gives a result. Such a use converts only in the import for reusable workflows, which converts that workflow together with this one."),
    ];

    private static IEnumerable<Elsa3ActivityMapEntry> HttpActivities() =>
    [
        Catalog("HttpEndpoint", "Elsa.HttpEndpoint",
            [
                Narrow("Path", "Path", Elsa3ValueContract.LiteralOnly) with { OnNull = NullRefused("The path is the address the endpoint listens on. Without one Elsa 3 could not route any request to this endpoint.") },
                Narrow("SupportedMethods", "SupportedMethods", Elsa3ValueContract.HttpEndpointMethods) with { OnNull = NullAsNull },
                Carry("Authorize", "Authorize") with { OnNull = NullUnbound },
                Carry("Policy", "Policy") with { OnNull = NullAsNull },
                Carry("RequestTimeout", "RequestTimeout") with { OnNull = NullAsNull },
                // No warning: Elsa 3 answered 413 itself too, unless the endpoint exposed the outcome, and that is refused below.
                Carry("RequestSizeLimit", "RequestSizeLimit") with { OnNull = NullAsNull },
                // Spec 1247: the upload limits carry over and are checked before dispatch, as Elsa 3 did without the outcomes.
                Carry("FileSizeLimit", "FileSizeLimit") with { OnNull = NullAsNull },
                Carry("AllowedFileExtensions", "AllowedFileExtensions") with { OnNull = NullAsNull },
                Carry("BlockedFileExtensions", "BlockedFileExtensions") with { OnNull = NullAsNull },
                Carry("AllowedMimeTypes", "AllowedMimeTypes") with { OnNull = NullAsNull },
                Removed("ExposeRequestTooLargeOutcome", "false"),
                Removed("ExposeFileTooLargeOutcome", "false"),
                Removed("ExposeInvalidFileExtensionOutcome", "false"),
                Removed("ExposeInvalidFileMimeTypeOutcome", "false"),
                Lost("Result", "Request"),
                CarryOutput("ParsedContent", "ParsedContent"),
                CarryOutput("RouteData", "RouteData"),
                Structure("QueryStringData", Elsa3MemberKind.Output),
                Structure("Headers", Elsa3MemberKind.Output),
                CarryOutput("Files", "Files"),
                CarryOutput("File", "File"),
                CanStartWorkflowCarried(),
                Synthetic("ResponseMode", "Sync")
            ],
            [
                Outcome("Done", "Done"),
                UnsupportedOutcome("Request too large", "Elsa 4 answers a request above the size limit with status 413 itself and has no outcome to connect activities to."),
                UnsupportedOutcome("File too large", "Elsa 4 refuses an upload outside the limits before the workflow starts; it has no outcome for it (#1115)."),
                UnsupportedOutcome("Invalid file extension", "Elsa 4 refuses an upload outside the limits before the workflow starts; it has no outcome for it (#1115)."),
                UnsupportedOutcome("Invalid file MIME type", "Elsa 4 refuses an upload outside the limits before the workflow starts; it has no outcome for it (#1115).")
            ],
            Elsa3NodeRewriteKind.HttpTriggerResponseMode),
        SendHttpRequest("SendHttpRequest", flow: false),
        SendHttpRequest("FlowSendHttpRequest", flow: true),
        Catalog("WriteHttpResponse", "Elsa.WriteHttpResponse",
            [
                Narrow("StatusCode", "StatusCode", Elsa3ValueContract.PositiveHttpResponseStatus) with
                {
                    OnNull = NullUnbound,
                    OnLiteralNull = NullRefused("Elsa 3 then set the response status to 0, which is not an HTTP status code. Elsa 4 would answer 200 instead, so the response would change."),
                    OnBlank = NullRefused("An empty text is not an HTTP status the conversion can carry over. Elsa 4 would answer 200 for it, and the workflow does not say 200.")
                },
                Narrow("Content", "Body", Elsa3ValueContract.HttpResponseBody) with { BehaviourWarning = HttpResponseJsonVariant, OnNull = NullAsNull },
                Carry("ContentType", "ContentType") with { OnNull = NullAsNull },
                Narrow("ResponseHeaders", "Headers", Elsa3ValueContract.HttpHeaderMap) with
                {
                    OnNull = NullRefused("Elsa 3 stops this activity with an error (a fault) when the response headers are null. An empty header map ('{}') means no extra headers and converts."),
                    OnLiteralNull = NullUnbound
                }
            ]),
        NoCounterpart("DownloadHttpFile", "Elsa 4 has no file download activity."),
        NoCounterpart("WriteFileHttpResponse", "Elsa 4 has no file response activity."),
    ];

    private static Elsa3ActivityMapEntry SendHttpRequest(string elsa3Type, bool flow)
    {
        var members = new List<Elsa3MemberRule>
        {
            Carry("Url", "Url") with { OnNull = NullRequired },
            Narrow("Method", "Method", Elsa3ValueContract.HttpMethodSupported) with
            {
                OnNull = NullUnbound, OnLiteralNull = NullUnbound,
                OnBlank = NullRefused("Elsa 3 used this empty text as the HTTP method as it was. Elsa 4 would send a GET instead, so the request would change.")
            },
            Narrow("Content", "Content", Elsa3ValueContract.HttpRequestContent) with { OnNull = NullAsNull },
            DefaultFlip("ContentType", "ContentType", "application/json", whenBound: "Content") with
            {
                OnNull = NullRefused("Elsa 3 sent the request without a body when the content type was null, even though Content has a value. Elsa 4 would send that Content, so the request would change. To keep sending no body, clear Content in Elsa 3.", whenBound: "Content"),
                OnAbsent = NullRefused("Elsa 3 sent the request without a body when there was no content type, even though Content has a value. Elsa 4 would send that Content, so the request would change. To keep sending no body, clear Content in Elsa 3.", whenBound: "Content"),
                OnLiteralNull = NullRefused("Elsa 3 sent the request without a body when the content type was null, even though Content has a value. Elsa 4 would send that Content, so the request would change. To keep sending no body, clear Content in Elsa 3.", whenBound: "Content"),
                OnBlank = NullRefused("Elsa 3.6 then sent the Content as JSON with the header 'Content-Type: application/json', without a charset. Elsa 4 adds 'charset=utf-8' to that header, so the request would change.", whenBound: "Content")
            },
            // #6339: the request rewrite reads Authorization, refuses a credential and points to an http connection. No
            // Authorization is carried, so Elsa 3's choice to validate it is dropped.
            Structure("Authorization", Elsa3MemberKind.Input),
            Structure("DisableAuthorizationHeaderValidation", Elsa3MemberKind.Input),
            Narrow("RequestHeaders", "RequestHeaders", Elsa3ValueContract.HttpHeaderMap) with { OnNull = NullRefused("Elsa 3 stops this activity with an error (a fault) when the request headers are null. An empty header map ('{}') means no extra headers and converts.") },
            Removed("EnableResiliency", "false"),
            CarryOutput("StatusCode", "StatusCode"),
            // Spec 1250 FR-014 … FR-016: the member pass decides by the capturing workflow variable's type.
            ParsedContentCapture("ParsedContent", "ResponseBody"),
            CarryOutput("ResponseHeaders", "ResponseHeaders"),
            // #6418: a Result capture that nothing reads is dropped; a use of the captured variable is refused where it is used.
            Lost("Result") with
            {
                DropWhenUnread = true,
                LostMessage = "Output '{0}' is captured into a variable. In Elsa 3 it was the HTTP response object itself, which Elsa 3 never saved with the workflow, so it was gone once the workflow paused or finished. Elsa 4 has no such output.",
                LostGuidance = "In Elsa 3, capture the outputs StatusCode, ParsedContent or ResponseHeaders into variables of their own and read those where the workflow read the response object. Then remove the Result capture and run the migration again. " +
                    "Before: Result captured into variable 'AcmeResponse'. After: StatusCode captured into variable 'AcmeStatus' and ParsedContent into 'AcmeBody', and the workflow reads those."
            }
        };
        if (flow)
        {
            members.Add(Narrow("ExpectedStatusCodes", "ExpectedStatusCodes", Elsa3ValueContract.NonemptyHttpStatusCodes) with
            {
                OnNull = NullEmits("[200]"), OnAbsent = NullEmits("[200]"),
                OnLiteralNull = NullRefused("With an empty list of expected status codes Elsa 3 went on from Done for every response, whatever its status. Elsa 4 goes on from Failed for a response whose status is not in the 200 range, so the workflow would take another path."),
                OnBlank = NullRefused("Elsa 3 read this blank as an empty list of expected status codes and went on from Done for every response, whatever its status. Elsa 4 goes on from Failed for a response whose status is not in the 200 range, so the workflow would take another path.")
            });
        }
        else
        {
            members.Add(UseRestriction("ExpectedStatusCodes", null));
            members.Add(UseRestriction("UnmatchedStatusCode", null));
            members.Add(UseRestriction("FailedToConnect", null));
            members.Add(UseRestriction("Timeout", null));
        }

        return Catalog(elsa3Type, "Elsa.SendHttpRequest",
            members.ToArray(),
            [
                // Elsa 3 fires Done with every response, next to the code or "Unmatched status code", but not on "Failed
                // to connect" or "Timeout" (FlowSendHttpRequest). With expected codes the Elsa 4 node has no Done, so
                // Done maps onto every response outcome; without codes Done stays Done (spec 1208 FR-029a). SendHttpRequest
                // completed with Done after every result, a failed connection and a time-out included, so its Done maps
                // onto those outcomes as well (#6341).
                flow ? Outcome("Done", ValueOutcomesPlaceholder) : Outcome("Done", ValueOutcomesPlaceholder, "Failed", "Timeout"),
                Outcome("Failed to connect", "Failed"),
                Outcome("Timeout", "Timeout"),
                Outcome("Unmatched status code", "Unmatched status code")
            ],
            Elsa3NodeRewriteKind.HttpRequest);
    }

    private static IEnumerable<Elsa3ActivityMapEntry> SchedulingActivities() =>
    [
        Catalog("Delay", "Elsa.Delay", [DefaultFlip("TimeSpan", "Duration", "00:01:00") with
        {
            OnLiteralNull = NullEmits("00:00:00"), OnBlank = NullEmits("00:00:00")
        }]),
        Catalog("Timer", "Elsa.Timer",
            [Narrow("Interval", "Interval", Elsa3ValueContract.PositiveLiteralTimeSpan, "00:01:00") with
            {
                OnLiteralNull = NullRefused("Elsa 3 read this interval as zero. Elsa 4 needs an interval above zero for a timer that repeats, for example '00:05:00' for every five minutes."),
                OnBlank = NullRefused("Elsa 3 can read a blank interval as zero. Elsa 4 needs an interval above zero for a timer that repeats, for example '00:05:00' for every five minutes.")
            }, StartOnly()]),
        Catalog("Cron", "Elsa.Cron",
            [
                Narrow("CronExpression", "Expression", Elsa3ValueContract.LiteralOnly) with
                {
                    OnNull = NullRefused("Elsa 3.6 scheduled nothing for an empty cron expression and completed the activity. The Elsa 4 Cron activity cannot work without an expression."),
                    OnAbsent = NullRefused("Elsa 3.6 scheduled nothing for a missing cron expression and completed the activity. The Elsa 4 Cron activity cannot work without an expression."),
                    OnBlank = NullRefused("Elsa 3.6 scheduled nothing for a blank cron expression and completed the activity. The Elsa 4 Cron activity cannot work without an expression.")
                },
                StartOnly()
            ]),
        NoCounterpart("StartAt", "Elsa 4 has no start-at trigger."),
    ];

    private static IEnumerable<Elsa3ActivityMapEntry> RuntimeActivities() =>
    [
        Catalog("Event", "Elsa.Event",
            [
                Carry("EventName", "EventName") with { OnNull = NullRequired },
                // Elsa 3's Result is the event payload; Elsa 4's Result is the event name, its payload output Payload (#3107).
                CarryOutput("Result", "Payload"),
                new Elsa3MemberRule("CanStartWorkflow", Elsa3MemberKind.CustomProperty, Elsa3MemberRuleKind.DefaultFlip, "CanStartWorkflow", Literal("false"))
            ],
            rewrite: Elsa3NodeRewriteKind.EventCorrelation),
        Catalog("PublishEvent", "Elsa.PublishEvent",
            [
                Carry("EventName", "EventName") with { OnNull = NullRequired },
                Carry("CorrelationId", "CorrelationId") with { OnNull = NullAsNull },
                Carry("IsLocalEvent", "IsLocalEvent") with { OnNull = NullUnbound },
                Narrow("Payload", "Payload", Elsa3ValueContract.JsonOnly) with { OnNull = NullAsNull }
            ]),
        // Spec 1245 FR-007, FR-009: Elsa 3 continued on Done after a child that finished, and a faulted child counts as
        // finished. A cancelled child never resumed an awaited Elsa 3 parent, so Cancelled stays unmapped (FR-011).
        Catalog("DispatchWorkflow", DispatchWorkflow, DispatchMembers(executeWorkflow: false),
            [Outcome("Done", "Dispatched", "Completed", "Faulted")],
            null,
            WaitedChildCancelledWithParent),
        // The rewrite always waits and raises ExecuteWorkflowDurable itself (FR-008).
        Catalog("ExecuteWorkflow", DispatchWorkflow, DispatchMembers(executeWorkflow: true),
            [Outcome("Done", "Completed", "Faulted")],
            Elsa3NodeRewriteKind.ExecuteWorkflowAsDispatch,
            WaitedChildCancelledWithParent),
        // Spec 1242: a structural activity whose Dispatch slot holds a DispatchWorkflow the rewrite generates from the
        // dispatch members, which are therefore structure here; the branches are ports the rewrite adds as slot children.
        Catalog("BulkDispatchWorkflows", BulkDispatchWorkflows,
            [
                Carry("Items", "Items") with { OnNull = NullUnbound },
                Structure("WorkflowDefinitionId", Elsa3MemberKind.Input),
                Structure("DefaultItemInputKey", Elsa3MemberKind.Input),
                Structure("CorrelationIdFunction", Elsa3MemberKind.Input),
                Structure("Input", Elsa3MemberKind.Input),
                Structure("WaitForCompletion", Elsa3MemberKind.Input),
                Structure("StartNewTrace", Elsa3MemberKind.Input),
                Structure("ChannelName", Elsa3MemberKind.Input),
                Structure("ChildCompleted", Elsa3MemberKind.Port),
                Structure("ChildFaulted", Elsa3MemberKind.Port)
            ],
            [],
            Elsa3NodeRewriteKind.BulkDispatchChild,
            BulkDispatchCapped,
            WaitedChildCancelledWithParent),
        NoCounterpart("RunTask", "Elsa 4 has no run-task activity."),
    ];

    private static Elsa3MemberRule[] DispatchMembers(bool executeWorkflow)
    {
        var members = new List<Elsa3MemberRule>
        {
            Narrow("WorkflowDefinitionId", "WorkflowDefinitionId", Elsa3ValueContract.DispatchTarget) with { OnNull = NullRequired },
            Carry("CorrelationId", "CorrelationId") with { OnNull = NullAsNull },
            Narrow("Input", "Inputs", Elsa3ValueContract.DispatchInputs) with { OnNull = NullAsNull },
            // Spec 1245 FR-006: an awaited Dispatch Result is the child's output dictionary, Elsa 4's Output. Execute
            // Workflow's Result wrapped it (FR-010): its reads are rewritten by value-flow lowering.
            executeWorkflow ? CarryOutput("Result", "Output") with { WrapsResult = true } : CarryOutput("Result", "Output")
        };
        if (executeWorkflow)
        {
            // FR-008: always literal true, emitted by the ExecuteWorkflowAsDispatch rewrite.
            members.Add(Structure("WaitForCompletion", Elsa3MemberKind.Input));
        }
        else
        {
            members.Add(Carry("WaitForCompletion", "WaitForCompletion") with { OnNull = NullUnbound });
            members.Add(Removed("StartNewTrace", "false"));
            members.Add(Removed("ChannelName"));
        }

        return members.ToArray();
    }

    private static IEnumerable<Elsa3ActivityMapEntry> JavaScript() =>
    [
        Catalog("RunJavaScript", RunJavaScript,
            [
                Narrow("Script", "script", Elsa3ValueContract.ScriptBody) with
                {
                    OnNull = NullRefused("Elsa 3 ran nothing for this activity, because it has no script. The Elsa 4 Run JavaScript activity needs a script."),
                    OnAbsent = NullRefused("Elsa 3 ran nothing for this activity, because it has no script. The Elsa 4 Run JavaScript activity needs a script."),
                    OnBlank = NullRefused("Elsa 3 ran nothing for this activity, because its script is blank. The Elsa 4 Run JavaScript activity needs a script.")
                },
                Carry("PossibleOutcomes", "possibleOutcomes") with { OnNull = NullAsNull },
                CarryOutput("Result", "result")
            ]),
            // Elsa 3 completes with Done unless the script calls setOutcome; Elsa 4 completes with Done unless the
            // converted script returns complete(result, outcomes) (spec 1208 FR-026, FR-027). Done maps to Done, so no
            // outcome rule: every Elsa 3 port the node emits is the same Elsa 4 port.
    ];
}
