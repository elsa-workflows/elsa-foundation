namespace Elsa.Workflows.Runtime.Core.Constants;

public static class RuntimeMetadataKeys
{
    /// <summary>Synthetic coalescing flush retains original logical owner inputs rather than creating new facts.</summary>
    public const string CoalescedFlush = "runtime.coalescing.flush";
    /// <summary>Explicit authored-control protocol declared by a structural consumer and admitted for one waited dispatch.</summary>
    public const string ChildControlConsumerKey = "runtime.childControlConsumerKey";
    public const string ChildControlConsumerVersion = "runtime.childControlConsumerVersion";
    /// <summary>Lookup hint only; a called root must still validate the complete committed dispatch boundary.</summary>
    public const string ChildControlDispatchId = "runtime.childControlDispatchId";
    public const string WorkflowExecutionOrigin = "runtime.workflowExecutionOrigin";
    public const string WorkflowStartedAt = "runtime.workflowStartedAt";
    /// <summary>Monotonic workflow marker indicating that native background work was admitted for this execution.</summary>
    public const string WorkflowHasBackgroundActivityWork = "runtime.hasBackgroundActivityWork";
    public const string CompletionOutcomeNames = "runtime.completionOutcomeNames";
    public const string CheckpointRequirement = "runtime.checkpointRequirement";
    public const string CheckpointRequirementMandatory = "Mandatory";
    /// <summary>
    /// Transport for the resolved <c>SideEffectProfile</c> of the CLR activity a pre-activation attempt-claim
    /// checkpoint belongs to. The contract is the source of truth; the claimer stamps the resolved
    /// value here so the coalescing persistence policy can decide whether the claim boundary may be deferred
    /// (<c>ReplaySafe</c>) or must flush immediately (<c>External</c> / absent). Its value is the profile name
    /// (<see cref="CheckpointSideEffectProfileReplaySafe"/> / <see cref="CheckpointSideEffectProfileExternal"/>).
    /// </summary>
    public const string CheckpointSideEffectProfile = "runtime.checkpointSideEffectProfile";
    public const string CheckpointSideEffectProfileExternal = "External";
    public const string CheckpointSideEffectProfileReplaySafe = "ReplaySafe";
    public const string ActivityExecutionId = "runtime.activityExecutionId";
    public const string InputFailureCode = "runtime.inputFailureCode";
    public const string InputEvaluationPhase = "runtime.inputEvaluationPhase";
    public const string InputKey = "runtime.inputKey";
    public const string ExpressionLanguage = "runtime.expressionLanguage";
    /// <summary>
    /// Attempt identity durably claimed by an InvokeActivity delivery before CLR activation. If the same open
    /// attempt is still claimed when the work item is redelivered, the runtime closes it and commits a fresh retry
    /// attempt before constructing another CLR activity instance.
    /// </summary>
    public const string ActivityAttemptActivationClaim = "runtime.activityAttemptActivationClaim";
    /// <summary>Scheduler work item that owns the active attempt claim, used to distinguish redelivery from a duplicate command.</summary>
    public const string ActivityAttemptActivationClaimWorkItemId = "runtime.activityAttemptActivationClaimWorkItemId";
    /// <summary>
    /// Scheduler work item whose initial activity activation durably completed. An invocation has exactly one
    /// initial activation, so this marker remains constant-size for the invocation lifetime.
    /// </summary>
    public const string ActivityActivationCompletedWorkItemId = "runtime.activityActivationCompletedWorkItemId";
    /// <summary>
    /// Scheduler work item that durably processed a completed child notification. Stored on the completed child,
    /// which owns exactly one parent-completion notification, instead of in an append-only parent history.
    /// </summary>
    public const string ParentCompletionProcessedWorkItemId = "runtime.parentCompletionProcessedWorkItemId";
    /// <summary>
    /// Combined parent-outcome work item committed with a child fault incident. Incident policy waits until
    /// the parent evaluation commits its processed marker or the parent can no longer consume the outcome.
    /// </summary>
    public const string ParentOutcomeWorkItemId = "runtime.parentOutcomeWorkItemId";
    /// <summary>Highest activity-attempt ordinal allocated before bounded diagnostic-history compaction.</summary>
    public const string ActivityAttemptOrdinalHighWatermark = "runtime.activityAttemptOrdinalHighWatermark";
    public const string BookmarkId = "runtime.bookmarkId";
    public const string CheckpointReason = "runtime.checkpointReason";
    public const string CancellationReason = "runtime.cancellationReason";
    public const string ChildExecutableNodeId = "runtime.childExecutableNodeId";
    public const string ChildFaulted = "runtime.childFaulted";
    /// <summary>
    /// Executable-node capability compiled from the node's activity type: <see cref="StructuralFaultHandlingChild"/>
    /// when it handles its children's faults, <see cref="StructuralFaultHandlingDescendant"/> when it also opted into
    /// descendant faults (spec 258 R-3). Absent for every other node.
    /// </summary>
    public const string StructuralFaultHandling = "runtime.structuralFaultHandling";
    public const string StructuralFaultHandlingChild = "child";
    public const string StructuralFaultHandlingDescendant = "descendant";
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
    /// <c>true</c> when a node may write every visible variable (spec 1231 FR-020a, FR-028): its activity type is marked
    /// <c>[AccessesUndeclaredVariables]</c>, or its script writes by a computed or opaque name. Absent otherwise.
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
    /// <summary>On a variable-write value snapshot (spec 1221 FR-025): the scope id and the version the write produced.</summary>
    public const string VariableWriteScopeId = "runtime.variableWrite.scopeId";
    /// <summary>
    /// On a closed scope's variable row (spec 1221 T003, ADR 0048 D-9): the variable's version, value digest and writer,
    /// the same per-variable version a frame keeps, so a row follows the same commit rule.
    /// </summary>
    public const string RowVariableVersion = "runtime.variable.version";
    public const string RowVariableDigest = "runtime.variable.digest";
    public const string RowVariableWriter = "runtime.variable.writer";
    public const string VariableWriteNewVersion = "runtime.variableWrite.newVersion";
    /// <summary>
    /// Executable-node capability compiled from the node's activity type when it implements
    /// <c>IRuntimeAcceptsRescheduledFaultedChild</c>; value <c>true</c>, absent for every other node (#3135).
    /// </summary>
    public const string AcceptsRescheduledFaultedChild = "runtime.acceptsRescheduledFaultedChild";
    /// <summary>Marks a child-fault evaluation work item that delivers a descendant's fault (spec 258 R-3).</summary>
    public const string DescendantFault = "runtime.descendantFault";
    /// <summary>The receiver's direct child the delivered descendant fault passed through.</summary>
    public const string DescendantFaultViaChildActivityExecutionId = "runtime.descendantFault.viaChildActivityExecutionId";
    /// <summary>The executable node id of <see cref="DescendantFaultViaChildActivityExecutionId"/>.</summary>
    public const string DescendantFaultViaChildExecutableNodeId = "runtime.descendantFault.viaChildExecutableNodeId";
    /// <summary>
    /// Descendant-fault work item that durably processed the faulted activity's fault, stored on the faulted activity
    /// beside <see cref="ParentCompletionProcessedWorkItemId"/>, which its direct parent already set.
    /// </summary>
    public const string DescendantFaultProcessedWorkItemId = "runtime.descendantFaultProcessedWorkItemId";
    public const string CausalActivityExecutionId = "runtime.causalActivityExecutionId";
    public const string CausalExecutableNodeId = "runtime.causalExecutableNodeId";
    public const string CausalIncidentId = "runtime.causalIncidentId";
    public const string CausationKind = "runtime.causationKind";
    public const string CommandId = "runtime.commandId";
    public const string CommandKind = "runtime.commandKind";
    public const string CompletedChildActivityExecutionId = "runtime.completedChildActivityExecutionId";
    public const string DispatchId = "runtime.dispatchId";
    /// <summary>
    /// Set to <c>"true"</c> on a <c>Deferred</c> dispatch result that was refused by live dispatch admission control
    /// (RB1, #1235). <c>Deferred</c> alone is ambiguous — the distributed leaf also returns it for "forwarded to the
    /// owning node" — so a caller that must distinguish backpressure from routing reads this key rather than guessing
    /// from the status. The HTTP start surface renders a marked result as 429.
    /// </summary>
    public const string DispatchShed = "runtime.dispatch.shed";
    /// <summary>Retry-After hint, in whole seconds, accompanying a <see cref="DispatchShed"/> result.</summary>
    public const string DispatchRetryAfterSeconds = "runtime.dispatch.retryAfterSeconds";
    /// <summary>
    /// Set to <c>"true"</c> on a <c>Deferred</c> result answered because the execution's mailbox was running another turn
    /// and the caller asked not to wait (<see cref="Models.WorkflowExecutionCommandDispatchOptions.DeferWhenBusy"/>, #6232).
    /// Nothing was admitted and no idempotency key was consumed.
    /// </summary>
    public const string DispatchMailboxBusy = "runtime.dispatch.mailboxBusy";
    /// <summary>
    /// Set to <c>"true"</c> on an <c>Accepted</c> result answered when the execution's mailbox admitted the command, while
    /// its turn runs on detached from the caller (<see cref="Models.WorkflowExecutionCommandDispatchOptions.DetachAfterAdmission"/>,
    /// #6232). The turn's own result goes to <see cref="Models.WorkflowExecutionCommandDispatchOptions.DetachedTurnCompleted"/>.
    /// </summary>
    public const string DispatchDetached = "runtime.dispatch.detached";
    /// <summary>
    /// Set to <c>"true"</c> on an <c>AcceptedButFaulted</c> dispatch result whose drain had a commit refused by a checkpoint
    /// rule (<see cref="Exceptions.RuntimeCheckpointCommitValidationException"/>). The runtime faults an execution a rule
    /// refused, but an execution whose first commit was refused has no accepted state to fault, so a caller that started it
    /// reads this key to tell that turn apart from one that faulted for another reason.
    /// </summary>
    public const string DispatchCheckpointRuleViolation = "runtime.dispatch.checkpointRuleViolation";
    public const string ChildWorkflowExecutionId = "runtime.childWorkflowExecutionId";
    public const string CreateBookmarkSchedulerWorkItemId = "runtime.createBookmarkSchedulerWorkItemId";
    public const string ExecutableArtifactHash = "runtime.executableArtifactHash";
    public const string ExecutableArtifactId = "runtime.executableArtifactId";
    public const string ExecutableArtifactVersion = "runtime.executableArtifactVersion";
    public const string ExecutableNodeId = "runtime.executableNodeId";
    public const string FaultInnerMessage = "runtime.faultInnerMessage";
    public const string FaultInnerType = "runtime.faultInnerType";
    public const string FaultMessage = "runtime.faultMessage";
    public const string FaultStackTrace = "runtime.faultStackTrace";
    public const string FaultSubStatus = "runtime.faultSubStatus";
    public const string FaultType = "runtime.faultType";
    public const string FlowchartExecutionScopeId = "flowchart.executionScopeId";
    public const string IncidentId = "runtime.incidentId";
    public const string InvokeReason = "runtime.invokeReason";
    public const string InvokeSchedulerWorkItemId = "runtime.invokeSchedulerWorkItemId";
    public const string InvokeSkipped = "runtime.invokeSkipped";
    public const string OutputName = "runtime.outputName";
    public const string StorageDriverKey = "runtime.storageDriverKey";

    /// <summary>
    /// Passive correlation identifier threaded through stimulus routing. Stamped as metadata on opted-in
    /// bookmarks and dispatch envelopes so a caller can scope resume delivery without the engine owning a
    /// correlation subsystem. Published trigger bindings retain their authored value in the dedicated
    /// <c>CorrelationScope</c> field instead; start fan-out does not use this metadata key. Absent when no
    /// correlation was supplied.
    /// </summary>
    public const string CorrelationId = "runtime.correlationId";
    public const string WorkflowDispatchId = "runtime.workflowDispatchId";

    /// <summary>
    /// Dispatch-record metadata, value <c>"true"</c>: the step resolved its target when it ran, so the committed record
    /// is what authorizes the child start (spec 1255 FR-007). Absent for a target pinned at publication.
    /// </summary>
    public const string DispatchTargetResolvedAtRunTime = "runtime.dispatch.targetResolvedAtRunTime";

    /// <summary>
    /// Operational-state metadata key carrying the highest execution-ownership fencing token ever issued for a
    /// workflow execution. Preserved across a lease release so a subsequent acquisition always issues a
    /// strictly greater token and a token is never reused. See
    /// <c>RuntimeExecutionOwnershipService</c> (engine package).
    /// </summary>
    public const string OwnershipFencingToken = "runtime.ownership.fencingToken";

    /// <summary>
    /// Durable tombstone on execution-ownership metadata. Preserved when ownership is reacquired so a stale
    /// workflow-execution identity cannot be recreated after its workflow state was deleted.
    /// </summary>
    public const string WorkflowExecutionDeletionTombstone = "runtime.workflowExecutionDeletionTombstone";

    /// <summary>
    /// System-metadata key on a workflow execution carrying the workflow instance name (#260). The compiled
    /// <c>SetInstanceName</c> workflow intrinsic folds it into the intrinsic-completed checkpoint's
    /// workflow-execution state change. Absent when no name has been assigned.
    /// </summary>
    public const string InstanceName = "runtime.instanceName";

    /// <summary>
    /// System-metadata key on a workflow execution recording the persistence mode the run executes under, as the name of
    /// a <see cref="Elsa.Workflows.Runtime.Core.Models.PersistenceMode"/> value. Resolved at start from the workflow's
    /// chosen mode over the host default. Later drains read it back, so a run keeps its mode after the host default is
    /// reconfigured, and the instance read model reports the mode the run actually used.
    /// </summary>
    public const string PersistenceMode = "runtime.persistenceMode";

    /// <summary>
    /// Metadata key on a durable value carrying a workflow identity slot (correlation id / instance name) for the
    /// execution-time expression carrier, tagged with the slot name (<c>"correlationId"</c> or
    /// <c>"instanceName"</c>). A <c>Correlate</c>/<c>SetName</c> leaf projects the assigned value into a durable
    /// value under a reserved <c>identity:</c> value id, so any activity invocation — including a concurrent sibling
    /// branch — re-lists it and populates <c>getCorrelationId()</c> / <c>getWorkflowInstanceName()</c> without a
    /// per-invocation workflow-execution-state read. Distinct from <see cref="InstanceName"/>,
    /// which is the persisted system-metadata home read for querying; both are written in the same commit.
    /// </summary>
    public const string IdentityName = "runtime.identityName";

    /// <summary>
    /// Metadata key on a durable value carrying a workflow variable value. Historical (#972): workflow
    /// variables now live in the canonical root variable frame, so nothing writes or reads this tag any
    /// more; the constant is retained only so historical durable rows remain identifiable.
    /// </summary>
    public const string VariableName = "runtime.variableName";

    /// <summary>
    /// Metadata key on a compiled output capture that targets a workflow-scope variable: its value is the
    /// variable's stable reference key — the key the capture's runtime write-back uses to address the
    /// canonical root variable frame (#972). Written by <c>RuntimeOutputCaptureCompiler</c> at publication.
    /// </summary>
    public const string TargetVariableReferenceKey = "targetVariableReferenceKey";

    /// <summary>
    /// Metadata key on a durable value carrying a workflow input value. Its presence marks the durable value
    /// as a persisted workflow input and its value is the input name, mirroring <see cref="OutputName"/>. Read
    /// by <c>RuntimeInputBindingStateProjection.ProjectWorkflowInputs</c> (engine package)
    /// to rebuild the <c>input.*</c> snapshot for input materialization.
    /// </summary>
    public const string InputName = "runtime.inputName";
    /// <summary>
    /// Metadata key on the durable value carrying the start stimulus payload. Its value is the
    /// reserved slot name <c>RuntimeWorkflowStateSeed.StimulusInputSlotName</c>. This is a dedicated channel,
    /// deliberately distinct from <see cref="InputName"/>: the stimulus payload never shares the workflow-input
    /// namespace, so it cannot collide with an author-declared input and cannot be injected through the
    /// caller-facing inputs bag of the execute API. Read by
    /// <c>RuntimeInputBindingStateProjection.ProjectStimulusInput</c> (engine package).
    /// </summary>
    public const string StimulusInputName = "runtime.stimulusInputName";
    /// <summary>
    /// Metadata key on the durable value carrying the executable node id of the trigger that started this
    /// execution. Its value is the reserved slot name
    /// <c>RuntimeWorkflowStateSeed.TriggerNodeIdSlotName</c>. Like <see cref="StimulusInputName"/> this is a
    /// dedicated, spoof-proof channel — deliberately distinct from <see cref="InputName"/>: the trigger-node
    /// identity never shares the workflow-input namespace, so it cannot collide with an author-declared input
    /// and cannot be injected through the caller-facing inputs bag of the execute API. A mid-flow HttpEndpoint
    /// receives it as typed invocation identity to tell whether it is the node that triggered this run and so
    /// should complete rather than suspend. Read by
    /// <c>RuntimeInputBindingStateProjection.ProjectTriggerNodeId</c>. Absent for direct (non-stimulus) runs.
    /// </summary>
    public const string TriggerNodeId = "runtime.triggerNodeId";
    /// <summary>
    /// Metadata key on the durable value carrying the matched trigger binding's free-form metadata map.
    /// Its value is the reserved slot name
    /// <c>RuntimeWorkflowStateSeed.TriggerMetadataSlotName</c>. Like <see cref="TriggerNodeId"/> this is a
    /// dedicated, spoof-proof channel — deliberately distinct from <see cref="InputName"/>: the trigger
    /// metadata (e.g. a BPMN start element id) never shares the workflow-input namespace, so it cannot
    /// collide with an author-declared input and cannot be injected through the caller-facing inputs bag.
    /// The payload is the serialized <c>string→string</c> map, carried verbatim from
    /// <c>WorkflowTriggerBinding.Metadata</c>. Read by
    /// <c>RuntimeInputBindingStateProjection.ProjectTriggerMetadata</c>. Absent for direct (non-stimulus)
    /// runs and for stimulus starts whose binding carried no metadata.
    /// </summary>
    public const string TriggerMetadataName = "runtime.triggerMetadataName";
    /// <summary>
    /// Metadata key marking a durable value's payload as sensitive (<c>"true"</c>). Read by the workflow-output
    /// read projection (#254 Seam R1): <c>RuntimeWorkflowOutputStateProjection</c> (engine package)
    /// threads it as <c>IsSensitive</c> into the <c>IRuntimePayloadCapturePolicy</c> consult, so a sensitive-marked
    /// output surfaces on the read edge as an explicit redacted marker even under a payload-capturing policy.
    /// The canonical <c>SetOutput</c> intrinsic carries sensitivity in its role-owned value envelope; this key
    /// remains the compatibility read-side marker for older durable-value records.
    /// </summary>
    public const string IsSensitive = "runtime.isSensitive";

    /// <summary>Compatibility metadata used when a role-owned envelope is projected from legacy durable-value state.</summary>
    public const string RequiresEncryption = "runtime.requiresEncryption";

    /// <summary>Compatibility metadata used when a role-owned envelope is projected from legacy durable-value state.</summary>
    public const string RedactionMode = "runtime.redactionMode";

    /// <summary>Compatibility metadata used when a role-owned envelope is projected from legacy durable-value state.</summary>
    public const string RetentionPolicy = "runtime.retentionPolicy";

    /// <summary>
    /// Inspection metadata marking a value snapshot whose envelope was withheld; the value is the
    /// <c>WithheldValueKind</c> name. A withheld snapshot never carries a payload.
    /// </summary>
    public const string WithheldKind = "runtime.withheldKind";

    /// <summary>Inspection metadata naming the secret reference behind a withheld input. A name is not a value.</summary>
    public const string SecretReferenceName = "runtime.secretReferenceName";

    /// <summary>The background coordinator's admitted-work marker on an activity execution.</summary>
    public const string BackgroundActivityWorkId = "runtime.backgroundActivityWorkId";

    public const string ParentActivityExecutionId = "runtime.parentActivityExecutionId";

    /// <summary>
    /// Metadata key on a container activity execution carrying the JSON snapshot of its
    /// container-scoped variable values (#210). The single source of truth for a concrete
    /// container execution's variable values: written when the scope mutates and read to rebuild the
    /// scope for descendant input evaluation and on resume.
    /// </summary>
    public const string ScopedVariableValues = "runtime.scopedVariableValues";

    /// <summary>
    /// Set on a container activity execution's state when its scope has completed (#210):
    /// the scope's values are no longer live for runtime expressions, and the rebuilt
    /// <see cref="Elsa.Expressions.Core.Models.VariableScope"/> is marked completed.
    /// </summary>
    public const string ScopedVariableScopeCompleted = "runtime.scopedVariableScopeCompleted";

    /// <summary>
    /// Set by a loop owner (<c>For</c>/<c>ForEach</c>/<c>While</c>/<c>Do</c>, #264–#267) in the body
    /// child's scheduling-provenance metadata: the loop owner's executable node id, used as the declaring
    /// scope id of the per-iteration variable scope (#259) the runtime layers onto the body.
    /// </summary>
    public const string LoopIterationOwnerNodeId = "runtime.loop.iterationOwnerNodeId";

    /// <summary>The authored name / reference key of the loop's per-iteration current-item variable.</summary>
    public const string LoopIterationItemName = "runtime.loop.iterationItemName";

    /// <summary>The JSON-encoded current-item value the loop publishes for this pass.</summary>
    public const string LoopIterationItemValue = "runtime.loop.iterationItemValue";

    /// <summary>Optional authored name / reference key of the loop's zero-based iteration-index variable.</summary>
    public const string LoopIterationIndexName = "runtime.loop.iterationIndexName";

    /// <summary>The JSON-encoded zero-based iteration index the loop publishes for this pass.</summary>
    public const string LoopIterationIndexValue = "runtime.loop.iterationIndexValue";

    public const string ParentCompletionReason = "runtime.parentCompletionReason";
    public const string ParentCompletionSchedulerWorkItemId = "runtime.parentCompletionSchedulerWorkItemId";

    // Provenance of a non-terminal child→parent notification evaluation.
    public const string NotifyParentSchedulerWorkItemId = "runtime.notifyParentSchedulerWorkItemId";
    public const string NotifyingChildActivityExecutionId = "runtime.notifyingChildActivityExecutionId";
    public const string ParentNotificationCode = "runtime.parentNotificationCode";
    /// <summary>On an incident a child-control consumer raised: the calling child whose control batches it was evaluating.</summary>
    public const string ChildControlActivityExecutionId = "runtime.childControlActivityExecutionId";
    public const string PinnedArtifactId = "runtime.pinnedArtifactId";
    public const string PinnedArtifactVersion = "runtime.pinnedArtifactVersion";
    public const string PinnedArtifactHash = "runtime.pinnedArtifactHash";
    public const string SourceReferenceId = "runtime.sourceReferenceId";
    public const string BoundaryInputName = "runtime.boundaryInputName";
    public const string BoundaryExecutionScopeId = "runtime.boundaryExecutionScopeId";
    public const string BoundaryValueRole = "runtime.boundaryValueRole";
    public const string BoundaryReferenceKey = "runtime.boundaryReferenceKey";
    /// <summary>Name of a graph variable row, so the runtime can expose it by name without the graph descriptor.</summary>
    public const string BoundaryVariableName = "runtime.boundaryVariableName";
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
    public const string RetrySourceActivityExecutionId = "runtime.retrySourceActivityExecutionId";
    public const string RetryReason = "runtime.retryReason";
    /// <summary>
    /// Logical operation key a structural parent assigns to a child in its scheduling metadata. The runtime surfaces it
    /// as <c>ActivityExecutionContext.OperationKey</c>; without it the key falls back to the first-attempt identity and
    /// then the invocation id. It is copied to boundary-retry and operator-retry successors.
    /// </summary>
    public const string OperationKey = "runtime.operationKey";
    /// <summary>Operation key of the effect a child acts on, assigned by its structural parent like <see cref="OperationKey"/>.</summary>
    public const string TargetOperationKey = "runtime.targetOperationKey";
    /// <summary>
    /// Set by the runtime on a <c>ScheduleActivity</c> work item that a structural parent staged with a due time (R-7,
    /// spec 261): the round-trip ("O") UTC time before which it must not be delivered. Its post-commit intent becomes
    /// available at that time, and on delivery the schedule handler acknowledges it without scheduling the child when
    /// the run is gone or terminal or the scheduling parent is no longer running. Never inherited by derived work.
    /// </summary>
    public const string ScheduleNotBefore = "runtime.scheduleNotBefore";
    /// <summary>Set on a successor that replaced a source activity execution through an alteration.</summary>
    public const string SupersedesActivityExecutionId = "runtime.supersedesActivityExecutionId";
    /// <summary>Set on the successor a <c>RetryFaultedActivity</c> alteration scheduled for a faulted source.</summary>
    public const string RetryOfActivityExecutionId = "runtime.retryOfActivityExecutionId";
    /// <summary>
    /// On a retry successor that runs on the input snapshot it carried over from its source (spec 1221 FR-014): the
    /// source's activity execution id. A background admission does not refresh such a snapshot. Absent on every row that
    /// read its inputs at its own Start.
    /// </summary>
    public const string InputSnapshotCarriedFrom = "runtime.inputSnapshotCarriedFrom";
    /// <summary>Activity execution id of the structural parent that kept a child fault's incident blocking for intervention.</summary>
    public const string InterventionRequestedBy = "runtime.interventionRequestedBy";
    /// <summary>Author-supplied reason a structural parent kept a child fault's incident blocking for intervention.</summary>
    public const string InterventionReason = "runtime.interventionReason";
    /// <summary>
    /// The decision codes a structural parent offered when it requested intervention (spec 260 R-5), as a JSON array in
    /// offer order, on the <c>WaitForIntervention</c> outcome metadata. Opaque to the runtime.
    /// </summary>
    public const string InterventionDecisions = "runtime.interventionDecisions";
    /// <summary>The decision code an operator chose, on the <c>OperatorDecision</c> outcome metadata.</summary>
    public const string InterventionDecision = "runtime.interventionDecision";
    /// <summary>
    /// Decision-delivery work item that durably processed an operator decision, stored on the requesting structural
    /// parent, so a repeated delivery of the same item is acknowledged without a second callback.
    /// </summary>
    public const string InterventionDecisionProcessedWorkItemId = "runtime.interventionDecisionProcessedWorkItemId";
    /// <summary>Provenance of a decision-delivery evaluation: the work item that delivered the operator's decision.</summary>
    public const string InterventionDecisionSchedulerWorkItemId = "runtime.interventionDecisionSchedulerWorkItemId";
    /// <summary>Action kind of the wait-for-intervention outcome an operator retry replaced on an incident.</summary>
    public const string PriorResolutionActionKind = "runtime.priorResolutionActionKind";
    /// <summary>System source of the wait-for-intervention outcome an operator retry replaced on an incident.</summary>
    public const string PriorResolutionSystemSource = "runtime.priorResolutionSystemSource";
    public const string ScopeCancellationReason = "runtime.scopeCancellationReason";
    /// <summary>Activity execution id of the structural parent that staged a child-subtree cancellation.</summary>
    public const string SubtreeCancellationRequestedBy = "runtime.subtreeCancellationRequestedBy";
    /// <summary>Activity execution id of the structural parent that absorbed a child fault.</summary>
    public const string FaultAbsorbedBy = "runtime.faultAbsorbedBy";
    /// <summary>Author-supplied reason a child fault was absorbed.</summary>
    public const string FaultAbsorptionReason = "runtime.faultAbsorptionReason";
    public const string Reason = "runtime.reason";
    public const string ResumeReason = "runtime.resumeReason";
    public const string ResumeSchedulerWorkItemId = "runtime.resumeSchedulerWorkItemId";
    public const string ResumeTargetId = "runtime.resumeTargetId";
    public const string ScheduleReason = "runtime.scheduleReason";
    public const string SchedulerWorkItemId = "runtime.schedulerWorkItemId";
    /// <summary>Retry mode the domain retry policy decided for a poisoned scheduler work item.</summary>
    public const string SchedulerPoisonRetryMode = "runtime.poison.retryMode";
    /// <summary>Reason the domain retry policy gave for its poison retry decision.</summary>
    public const string SchedulerPoisonRetryReason = "runtime.poison.retryReason";
    /// <summary>Handler whose dispatch fault poisoned the scheduler work item.</summary>
    public const string SchedulerPoisonHandlerName = "runtime.poison.handlerName";
    /// <summary>Number of dispatch failures recorded for the poisoned scheduler work item.</summary>
    public const string SchedulerPoisonFailureCount = "runtime.poison.failureCount";
    public const string StartReason = "runtime.startReason";
    public const string StartSchedulerWorkItemId = "runtime.startSchedulerWorkItemId";
    public const string StimulusHash = "runtime.stimulusHash";
    public const string StimulusType = "runtime.stimulusType";
    public const string SuspendReason = "runtime.suspendReason";
    /// <summary>The script body input of an activity whose consumed result distinguishes no value from null.</summary>
    /// <summary>Retains an external minimum policy when an explicit null has no external payload to store.</summary>
    /// <summary>Prior committed absent inputs retained by a closed-boundary retry, as reference keys.</summary>
    public const string RetryAbsentBoundaryInputs = "runtime.retry.absentBoundaryInputs";
    public const string NullMinimumStorage = "runtime.null.minimumStorage";
    public const string ScriptResultInputKey = "runtime.script.result-input";
    /// <summary>A literal script body contains no return statement; a consumed result cannot be published.</summary>
    public const string ScriptBodyWithoutReturn = "runtime.script.without-return";
}
