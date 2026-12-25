namespace Elsa.Workflows.Runtime.Core.Constants;

public static class RuntimeMetadataKeys
{
    internal const string KernelPersistenceOutcome = "elsa.kernel.start.persistence-outcome";
    internal const string KernelStartActorStatus = "elsa.kernel.start.actor-status";

    public const string CheckpointReason = "runtime.checkpointReason";
    /// <summary>
    /// The node's lost-update mode (spec 1221 FR-012), pinned by the publish compiler from the activity type's
    /// declaration or the node's own setting: <see cref="LostUpdateModeFault"/> for strict read-modify-write. Absent
    /// for the default mode (last write wins with a lost-update warning).
    /// </summary>
    public const string LostUpdateMode = "runtime.lostUpdateMode";
    public const string LostUpdateModeFault = "fault";
    /// <summary>
    /// A node's may-write set (spec 1231 FR-019, FR-024), pinned by the publish compiler: the variables its step body can
    /// change, as a JSON array of <c>{ "scopeId", "variableKey", "name" }</c>. Absent when the body writes no variable.
    /// </summary>
    public const string MayWriteVariables = "runtime.mayWriteVariables";
    /// <summary>
    /// <c>true</c> when a node may write every visible variable (spec 1231 FR-020a, FR-028): its script writes by a
    /// computed or opaque name. Absent otherwise.
    /// </summary>
    public const string MayWriteEveryVisibleVariable = "runtime.mayWriteEveryVisibleVariable";
    /// <summary>
    /// Whether a background node's inputs are refreshed at admission when a variable they read changed since Start
    /// (spec 1221 FR-018, FR-019), pinned by the publish compiler from the node's setting: <see cref="BackgroundInputRefreshOff"/>
    /// turns the refresh off, so a stale base meets the commit rule instead. Absent means on.
    /// </summary>
    public const string BackgroundInputRefresh = "runtime.backgroundInputRefresh";
    public const string BackgroundInputRefreshOff = "off";
    /// <summary>
    /// The script body read plan of a script activity node (spec 1222 FR-004, FR-033): the variables its script names
    /// literally, pinned at publish, and its fallback marker, as <see cref="Models.ScriptBodyReadPlan"/> JSON. Kept apart
    /// from the input snapshot: body reads go through the body's variable session, never into the snapshot. Absent when
    /// the body reads no variable.
    /// </summary>
    public const string ScriptBodyReadPlan = "runtime.scriptBodyReadPlan";
    public const string CausalActivityExecutionId = "runtime.causalActivityExecutionId";
    public const string CausalExecutableNodeId = "runtime.causalExecutableNodeId";
    public const string CausalIncidentId = "runtime.causalIncidentId";
    public const string CausationKind = "runtime.causationKind";
    public const string CompletedChildActivityExecutionId = "runtime.completedChildActivityExecutionId";
    /// <summary>
    /// Set to <c>"true"</c> on a <c>Deferred</c> dispatch result that was refused by live dispatch admission control
    /// (RB1, #1235). <c>Deferred</c> alone is ambiguous — the distributed leaf also returns it for "forwarded to the
    /// owning node" — so a caller that must distinguish backpressure from routing reads this key rather than guessing
    /// from the status. The HTTP start surface renders a marked result as 429.
    /// </summary>
    public const string DispatchShed = "runtime.dispatch.shed";
    /// <summary>Retry-After hint, in whole seconds, accompanying a <see cref="DispatchShed"/> result.</summary>
    public const string DispatchRetryAfterSeconds = "runtime.dispatch.retryAfterSeconds";
    public const string FaultSubStatus = "runtime.faultSubStatus";
    public const string StorageDriverKey = "runtime.storageDriverKey";

    /// <summary>
    /// Passive correlation identifier threaded through stimulus routing. Stamped as metadata on opted-in
    /// bookmarks and dispatch envelopes so a caller can scope resume delivery without the engine owning a
    /// correlation subsystem. Published trigger bindings retain their authored value in the dedicated
    /// <c>CorrelationScope</c> field instead; start fan-out does not use this metadata key. Absent when no
    /// correlation was supplied.
    /// </summary>
    public const string CorrelationId = "runtime.correlationId";

    /// <summary>
    /// System-metadata key on a workflow execution carrying the workflow instance name (#260). The compiled
    /// <c>SetInstanceName</c> workflow intrinsic folds it into the intrinsic-completed checkpoint's
    /// workflow-execution state change. Absent when no name has been assigned.
    /// </summary>
    public const string InstanceName = "runtime.instanceName";

    /// <summary>The name of the variable a compiled output capture writes.</summary>
    public const string VariableName = "runtime.variableName";

    /// <summary>
    /// Metadata key on a compiled output capture that targets a workflow-scope variable: its value is the
    /// variable's stable reference key — the key the capture's runtime write-back uses to address the
    /// canonical root variable frame (#972). Written by <c>RuntimeOutputCaptureCompiler</c> at publication.
    /// </summary>
    public const string TargetVariableReferenceKey = "targetVariableReferenceKey";

    /// <summary>Marks a compiled output capture whose value is sensitive (<c>"true"</c>).</summary>
    public const string IsSensitive = "runtime.isSensitive";

    /// <summary>
    /// Inspection metadata marking a value snapshot whose envelope was withheld; the value is the
    /// <c>WithheldValueKind</c> name. A withheld snapshot never carries a payload.
    /// </summary>
    public const string WithheldKind = "runtime.withheldKind";

    /// <summary>Inspection metadata naming the secret reference behind a withheld input. A name is not a value.</summary>
    public const string SecretReferenceName = "runtime.secretReferenceName";

    public const string ParentActivityExecutionId = "runtime.parentActivityExecutionId";

    public const string NotifyingChildActivityExecutionId = "runtime.notifyingChildActivityExecutionId";
    /// <summary>On an incident a child-control consumer raised: the calling child whose control batches it was evaluating.</summary>
    public const string ChildControlActivityExecutionId = "runtime.childControlActivityExecutionId";
    /// <summary>
    /// Executable-node metadata marking a boundary whose body is a closed value scope. Placement stamps it
    /// only from the boundary's hashed descriptor (<c>scopeModel: closed</c>), so two executables with the same artifact
    /// hash never differ in it. Below such a boundary the request inputs and the root variable frame are the
    /// boundary's own, and the caller's are not visible.
    /// </summary>
    public const string ActivityExecutionScope = "runtime.activityExecutionScope";
    public const string ActivityExecutionScopeClosed = "closed";
    /// <summary>Placed boundary node id a capture into a graph variable writes into.</summary>
    public const string CaptureTargetScopeId = "runtime.captureTargetScopeId";
    /// <summary>
    /// Logical operation key a structural parent assigns to a child in its scheduling metadata. The runtime surfaces it
    /// as <c>ActivityExecutionContext.OperationKey</c>; without it the key falls back to the first-attempt identity and
    /// then the invocation id. It is copied to boundary-retry and operator-retry successors.
    /// </summary>
    public const string OperationKey = "runtime.operationKey";
    /// <summary>Operation key of the effect a child acts on, assigned by its structural parent like <see cref="OperationKey"/>.</summary>
    public const string TargetOperationKey = "runtime.targetOperationKey";
    /// <summary>The exact relative path of a detached standalone HTTP request when the transport can verify its encoding.</summary>
    public const string StandaloneHttpExactPath = "runtime.standaloneHttpExactPath";
    public const string ScriptResultInputKey = "runtime.script.result-input";
    /// <summary>A literal script body contains no return statement; a consumed result cannot be published.</summary>
    public const string ScriptBodyWithoutReturn = "runtime.script.without-return";
}
