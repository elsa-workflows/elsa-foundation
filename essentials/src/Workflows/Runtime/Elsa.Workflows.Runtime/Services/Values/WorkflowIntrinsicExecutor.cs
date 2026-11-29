using System.Text.Json;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Services;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Services.WorkHandlers;

namespace Elsa.Workflows.Runtime.Services.Values;

/// <summary>
/// Executes graph-visible engine value operations without activating CLR activities or creating activity DI scopes.
/// </summary>
public sealed class WorkflowIntrinsicExecutor(
    IWorkflowExecutionStateStore workflowExecutionStateStore,
    IActivityExecutionStateStore activityExecutionStateStore,
    IRuntimeInputBindingResolver inputBindingResolver,
    IDurableValueStateStore durableValueStateStore,
    IRuntimeActivityExecutionInspectionAccumulator inspectionAccumulator,
    TimeProvider timeProvider,
    IExternalPayloadStore? externalPayloadStore = null,
    IPortableExpressionEvaluator? portableExpressionEvaluator = null,
    IRuntimeValueConversionExecutor? valueConversionExecutor = null,
    IWorkflowExecutableInputValidator? inputValidator = null,
    IRuntimePayloadCapturePolicy? payloadCapturePolicy = null) : IWorkflowStateChangePreparer
{
    private readonly IRuntimePayloadCapturePolicy _payloadCapturePolicy = payloadCapturePolicy ?? new Elsa.Workflows.Runtime.Services.ActivityExecutions.DefaultRuntimePayloadCapturePolicy();
    private readonly IRuntimeDurableValueStorageDriverRegistry? _storageDrivers;
    private readonly IWellKnownTypeRegistry? _typeRegistry;
    private readonly IRuntimeTypeNullability? _typeDescriptors;

    public WorkflowIntrinsicExecutor(IWellKnownTypeRegistry typeRegistry, IRuntimeTypeNullability typeDescriptors,
        IWorkflowExecutionStateStore workflowExecutionStateStore, IActivityExecutionStateStore activityExecutionStateStore,
        IRuntimeInputBindingResolver inputBindingResolver, IDurableValueStateStore durableValueStateStore,
        IRuntimeActivityExecutionInspectionAccumulator inspectionAccumulator, TimeProvider timeProvider,
        IRuntimeDurableValueStorageDriverRegistry storageDrivers, IExternalPayloadStore? externalPayloadStore = null,
        IPortableExpressionEvaluator? portableExpressionEvaluator = null, IRuntimeValueConversionExecutor? valueConversionExecutor = null,
        IWorkflowExecutableInputValidator? inputValidator = null, IRuntimePayloadCapturePolicy? payloadCapturePolicy = null)
        : this(workflowExecutionStateStore, activityExecutionStateStore, inputBindingResolver, durableValueStateStore,
            inspectionAccumulator, timeProvider, storageDrivers, externalPayloadStore, portableExpressionEvaluator,
            valueConversionExecutor, inputValidator, payloadCapturePolicy)
    {
        _typeRegistry = typeRegistry;
        _typeDescriptors = typeDescriptors;
        _portableExpressionEvaluator = new(portableExpressionEvaluator, externalPayloadStore, valueConversionExecutor, typeRegistry, typeDescriptors);
    }

    public WorkflowIntrinsicExecutor(IWorkflowExecutionStateStore workflowExecutionStateStore,
        IActivityExecutionStateStore activityExecutionStateStore, IRuntimeInputBindingResolver inputBindingResolver,
        IDurableValueStateStore durableValueStateStore, IRuntimeActivityExecutionInspectionAccumulator inspectionAccumulator,
        TimeProvider timeProvider, IRuntimeDurableValueStorageDriverRegistry storageDrivers,
        IExternalPayloadStore? externalPayloadStore = null, IPortableExpressionEvaluator? portableExpressionEvaluator = null,
        IRuntimeValueConversionExecutor? valueConversionExecutor = null, IWorkflowExecutableInputValidator? inputValidator = null,
        IRuntimePayloadCapturePolicy? payloadCapturePolicy = null)
        : this(workflowExecutionStateStore, activityExecutionStateStore, inputBindingResolver, durableValueStateStore,
            inspectionAccumulator, timeProvider, externalPayloadStore, portableExpressionEvaluator, valueConversionExecutor, inputValidator, payloadCapturePolicy)
    {
        _storageDrivers = storageDrivers;
    }

    private readonly IRuntimeValueConversionExecutor _valueConversionExecutor = valueConversionExecutor ?? new RuntimeValueConversionExecutor();
    private readonly RuntimePortableExpressionEvaluator _portableExpressionEvaluator = new(portableExpressionEvaluator, externalPayloadStore, valueConversionExecutor);
    private readonly RuntimeExternalEnvelopeStorage _externalEnvelopeStorage = new(externalPayloadStore);

    public async ValueTask<RuntimeCheckpointCommit> ExecuteAsync(
        RuntimeSchedulerWorkItem startWorkItem,
        RuntimeStartActivityCommandPayload startPayload,
        WorkflowExecutable executable,
        ExecutableNode node,
        ActivityExecutionState intrinsicState,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(startWorkItem);
        ArgumentNullException.ThrowIfNull(startPayload);
        ArgumentNullException.ThrowIfNull(executable);
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(intrinsicState);
        cancellationToken.ThrowIfCancellationRequested();

        if (node.IntrinsicKind is null)
            throw new InvalidOperationException($"Executable node '{node.ExecutableNodeId}' is not an engine intrinsic.");
        if (node.ActivityContract is not null)
            throw new InvalidOperationException($"Executable node '{node.ExecutableNodeId}' cannot execute as both a CLR activity and an intrinsic.");
        if (intrinsicState.Status != ActivityExecutionStatus.Scheduled)
            throw new InvalidOperationException($"Intrinsic execution '{intrinsicState.InvocationId}' must be Scheduled before execution; current status is '{intrinsicState.Status}'.");

        var intrinsicKind = node.IntrinsicKind.Value;
        return intrinsicKind switch
        {
            WorkflowIntrinsicKind.Set or WorkflowIntrinsicKind.Merge or WorkflowIntrinsicKind.Reduce => await ExecuteVariableWriteAsync(
                startWorkItem,
                startPayload,
                executable,
                node,
                intrinsicState,
                intrinsicKind,
                cancellationToken),
            WorkflowIntrinsicKind.Return or WorkflowIntrinsicKind.Control => await ExecuteResultAsync(
                startWorkItem,
                startPayload,
                executable,
                node,
                intrinsicState,
                intrinsicKind,
                cancellationToken),
            WorkflowIntrinsicKind.SetCorrelationId or WorkflowIntrinsicKind.SetInstanceName => await ExecuteIdentityEffectAsync(
                startWorkItem,
                startPayload,
                executable,
                node,
                intrinsicState,
                intrinsicKind,
                cancellationToken),
            WorkflowIntrinsicKind.SetOutput => await ExecuteSetOutputAsync(
                startWorkItem,
                startPayload,
                executable,
                node,
                intrinsicState,
                cancellationToken),
            WorkflowIntrinsicKind.Finish => await ExecuteFinishAsync(
                startWorkItem,
                startPayload,
                executable,
                node,
                intrinsicState,
                cancellationToken),
            _ => throw new NotSupportedException($"Workflow intrinsic '{intrinsicKind}' is not implemented by the value-flow executor.")
        };
    }

    private async ValueTask<RuntimeCheckpointCommit> ExecuteVariableWriteAsync(
        RuntimeSchedulerWorkItem startWorkItem,
        RuntimeStartActivityCommandPayload startPayload,
        WorkflowExecutable executable,
        ExecutableNode node,
        ActivityExecutionState intrinsicState,
        WorkflowIntrinsicKind intrinsicKind,
        CancellationToken cancellationToken)
    {
        var target = node.IntrinsicVariable
            ?? throw new InvalidOperationException($"{intrinsicKind} intrinsic '{node.ExecutableNodeId}' has no variable target.");
        if (!node.InputBindings.TryGetValue(WorkflowIntrinsicInputKeys.Value, out var valueBinding))
            throw new InvalidOperationException($"{intrinsicKind} intrinsic '{node.ExecutableNodeId}' has no '{WorkflowIntrinsicInputKeys.Value}' binding.");

        var workflowState = await workflowExecutionStateStore.FindAsync(startWorkItem.WorkflowExecutionId, cancellationToken)
            ?? throw new InvalidOperationException($"{intrinsicKind} intrinsic '{node.ExecutableNodeId}' references missing workflow execution '{startWorkItem.WorkflowExecutionId}'.");
        var runtimeView = await activityExecutionStateStore.ListAllAsync(startWorkItem.WorkflowExecutionId, cancellationToken);
        // Spec 1244 FR-003: a Set in a reusable body that targets the body's own variable (placement remapped it to the
        // boundary's placed node id) writes the boundary's variable row, never a frame above it.
        if (BoundaryOwning(intrinsicState, runtimeView, target.DeclaringScopeId) is { } boundary)
        {
            if (intrinsicKind != WorkflowIntrinsicKind.Set)
                throw new InvalidOperationException($"{intrinsicKind} intrinsic '{node.ExecutableNodeId}' cannot write a reusable activity's own variable '{target.VariableKey}'; only Set can.");
            return await ExecuteBoundaryVariableWriteAsync(startWorkItem, startPayload, executable, node, intrinsicState, workflowState,
                runtimeView, boundary, target, valueBinding, cancellationToken);
        }

        var frameOwner = ResolveVisibleFrame(workflowState, intrinsicState, runtimeView, target.DeclaringScopeId);
        var warnings = new ExecutionWarningCollector();
        var value = await MaterializeValueAsync(
            valueBinding,
            workflowState,
            intrinsicState,
            executable,
            runtimeView,
            cancellationToken,
            validateAssignmentPayload: true, warnings: warnings, targetLabel: $"Variable '{target.VariableKey}' in scope '{target.DeclaringScopeId}'");
        intrinsicState = intrinsicState.WithWarnings(warnings.Warnings);
        ValidateAssignment(frameOwner.Frame, target.VariableKey, valueBinding, value, node.ExecutableNodeId);

        // Spec 1221: the intrinsic reads its value and commits the write in this one dispatch, so nothing can move the
        // variable in between. Its write is committed as a blind write (D-8) and recorded in the write history.
        var writer = new VariableWriter(VariableWriteSource.Intrinsic, node.ExecutableNodeId, intrinsicState.InvocationId);
        var write = frameOwner.Frame.Commit(target.VariableKey, value, frameOwner.Frame.Revision, writeBase: null, Elsa.Primitives.Models.LostUpdateMode.Default, writer);
        var changedFrame = write.Frame;
        if (VariableWriteRecord.IsRecorded(write.Decision))
            intrinsicState = intrinsicState.WithVariableWrites(
                [VariableWriteRecord.From(frameOwner.Frame, write, target.VariableKey, writer, timeProvider.GetUtcNow())]);
        WorkflowExecutionState? changedWorkflow = null;
        ActivityExecutionState? changedActivityOwner = null;
        if (frameOwner.WorkflowOwned)
            changedWorkflow = workflowState with { RootVariableFrame = changedFrame };
        else
            changedActivityOwner = frameOwner.ActivityOwner! with { VariableFrame = changedFrame };

        return await CompleteIntrinsicAsync(
            startWorkItem,
            startPayload,
            executable,
            node,
            intrinsicState,
            intrinsicKind,
            completionResult: null,
            OutcomeSelection.Unspecified,
            changedWorkflow,
            changedActivityOwner,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["runtime.variableFrameId"] = changedFrame.FrameId,
                ["runtime.variableFrameRevision"] = changedFrame.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["runtime.variableKey"] = target.VariableKey
            },
            cancellationToken);
    }

    /// <summary>
    /// The nearest closed boundary above <paramref name="intrinsicState"/> when <paramref name="declaringScopeId"/> is its
    /// placed node id (the scope the body's own variables are addressed by); otherwise null.
    /// </summary>
    private static ActivityExecutionState? BoundaryOwning(
        ActivityExecutionState intrinsicState,
        IReadOnlyCollection<ActivityExecutionState> runtimeView,
        string declaringScopeId)
    {
        var byId = runtimeView.ToDictionary(state => state.InvocationId, StringComparer.Ordinal);
        return RuntimeClosedScope.NearestBoundaryId(intrinsicState, byId) is { } boundaryId &&
               byId.TryGetValue(boundaryId, out var boundary) &&
               StringComparer.Ordinal.Equals(boundary.Execution.ExecutableNodeId, declaringScopeId)
            ? boundary
            : null;
    }

    /// <summary>
    /// Spec 1244 FR-003/FR-004/FR-015: a body Set of its reusable activity's own variable. The value is re-encoded into the
    /// boundary's variable row and judged by the same row write a step's session write uses (spec 1241; ADR 0092 D-9),
    /// with the intrinsic as the recorded writer. It commits with this step or not at all. A value that needs encryption
    /// or external storage faults the step: a body variable row cannot hold it yet.
    /// </summary>
    private async ValueTask<RuntimeCheckpointCommit> ExecuteBoundaryVariableWriteAsync(
        RuntimeSchedulerWorkItem startWorkItem,
        RuntimeStartActivityCommandPayload startPayload,
        WorkflowExecutable executable,
        ExecutableNode node,
        ActivityExecutionState intrinsicState,
        WorkflowExecutionState workflowState,
        IReadOnlyCollection<ActivityExecutionState> runtimeView,
        ActivityExecutionState boundary,
        RuntimeVariableReference target,
        RuntimeInputBinding valueBinding,
        CancellationToken cancellationToken)
    {
        var workflowId = startWorkItem.WorkflowExecutionId;
        var rowId = ActivityExecutionScopeKeys.Variable(boundary.InvocationId, target.VariableKey);
        var stored = await durableValueStateStore.FindAsync(workflowId, rowId, cancellationToken)
                     ?? throw new InvalidOperationException(
                         $"Set intrinsic '{node.ExecutableNodeId}' targets variable '{target.VariableKey}', which its reusable activity's body does not store.");
        var warnings = new ExecutionWarningCollector();
        var value = await MaterializeValueAsync(
            valueBinding,
            workflowState,
            intrinsicState,
            executable,
            runtimeView,
            cancellationToken,
            validateAssignmentPayload: true, warnings: warnings, targetLabel: $"Variable '{target.VariableKey}' of reusable activity '{boundary.Execution.ExecutableNodeId}'");
        intrinsicState = intrinsicState.WithWarnings(warnings.Warnings);
        ValidateAssignment(ClosedScopeVariableRows.ReadFrame(boundary, [stored]), target.VariableKey, valueBinding, value, node.ExecutableNodeId);
        if (value.Policy.RequiresEncryption || value.Policy.Storage != DurableValueStorage.Inline || value.ExternalReference is not null)
            throw new InvalidOperationException(
                $"Set intrinsic '{node.ExecutableNodeId}' cannot write reusable activity variable '{target.VariableKey}': its value requires encryption or external storage, which a reusable activity's variable cannot hold yet.");

        var occurredAt = timeProvider.GetUtcNow();
        var storageDrivers = _storageDrivers ?? throw new InvalidOperationException("Reusable activity variables require a durable value storage driver registry.");
        var written = await ClosedScopeVariableRows.EncodeAsync(storageDrivers, stored, value, occurredAt, cancellationToken);
        var writer = new VariableWriter(VariableWriteSource.Intrinsic, node.ExecutableNodeId, intrinsicState.InvocationId);
        // The intrinsic reads its value and commits the write in this one dispatch: a blind write (spec 1221 D-8).
        var (row, record, versioned) = ClosedScopeVariableRows.Judge(boundary, stored, written, writeBase: null,
            Elsa.Primitives.Models.LostUpdateMode.Default, writer, value.Policy, occurredAt);
        if (record is not null)
            intrinsicState = intrinsicState.WithVariableWrites([record]);
        var rowFrame = ClosedScopeVariableRows.ReadFrame(boundary, versioned is null ? [] : [versioned]);

        return await CompleteIntrinsicAsync(
            startWorkItem,
            startPayload,
            executable,
            node,
            intrinsicState,
            WorkflowIntrinsicKind.Set,
            completionResult: null,
            OutcomeSelection.Unspecified,
            changedWorkflow: null,
            changedActivityOwner: null,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["runtime.variableFrameId"] = rowFrame.FrameId,
                ["runtime.variableKey"] = target.VariableKey
            },
            cancellationToken,
            [row],
            writtenRows: rowFrame);
    }

    private async ValueTask<RuntimeCheckpointCommit> ExecuteResultAsync(
        RuntimeSchedulerWorkItem startWorkItem,
        RuntimeStartActivityCommandPayload startPayload,
        WorkflowExecutable executable,
        ExecutableNode node,
        ActivityExecutionState intrinsicState,
        WorkflowIntrinsicKind intrinsicKind,
        CancellationToken cancellationToken)
    {
        var inputKey = intrinsicKind == WorkflowIntrinsicKind.Control
            ? WorkflowIntrinsicInputKeys.Outcome
            : WorkflowIntrinsicInputKeys.Value;
        if (!node.InputBindings.TryGetValue(inputKey, out var binding))
            throw new InvalidOperationException($"{intrinsicKind} intrinsic '{node.ExecutableNodeId}' has no '{inputKey}' binding.");

        var workflowState = await workflowExecutionStateStore.FindAsync(startWorkItem.WorkflowExecutionId, cancellationToken)
            ?? throw new InvalidOperationException($"{intrinsicKind} intrinsic '{node.ExecutableNodeId}' references missing workflow execution '{startWorkItem.WorkflowExecutionId}'.");
        var runtimeView = await activityExecutionStateStore.ListAllAsync(startWorkItem.WorkflowExecutionId, cancellationToken);
        var materialized = await MaterializeValueAsync(
            binding,
            workflowState,
            intrinsicState,
            executable,
            runtimeView,
            cancellationToken);

        OutcomeSelection selection;
        ValueEnvelope result;
        if (intrinsicKind == WorkflowIntrinsicKind.Control)
        {
            ThrowIfWithheld(materialized, inputKey);
            if (materialized.Presence != ValuePresence.Present ||
                materialized.InlineValue is not { ValueKind: JsonValueKind.String } outcomeValue ||
                string.IsNullOrWhiteSpace(outcomeValue.GetString()))
            {
                throw new InvalidOperationException($"Control intrinsic '{node.ExecutableNodeId}' requires a non-blank literal outcome key.");
            }

            selection = OutcomeSelection.Named(outcomeValue.GetString()!);
            var unitType = new ValueTypeDescriptor("Elsa.Activities.Runtime.Core.Models.ActivityUnit");
            result = ValueEnvelope.Inline(
                unitType,
                JsonSerializer.SerializeToElement(ActivityUnit.Value, Elsa.Serialization.Core.JsonBaseline.Options),
                ValueProtectionPolicy.InstanceInline);
        }
        else
        {
            // A withheld value (its policy requires encryption) stays the result as its marker, holding no value, as Set
            // keeps one in a variable. The runtime's activity-result readers, an input binding and an expression
            // parameter, refuse it with VF-ACT-010.
            selection = OutcomeSelection.Unspecified;
            result = materialized;
        }

        return await CompleteIntrinsicAsync(
            startWorkItem,
            startPayload,
            executable,
            node,
            intrinsicState,
            intrinsicKind,
            result,
            selection,
            changedWorkflow: null,
            changedActivityOwner: null,
            metadataAdditions: null,
            cancellationToken);
    }

    private async ValueTask<RuntimeCheckpointCommit> ExecuteIdentityEffectAsync(
        RuntimeSchedulerWorkItem startWorkItem,
        RuntimeStartActivityCommandPayload startPayload,
        WorkflowExecutable executable,
        ExecutableNode node,
        ActivityExecutionState intrinsicState,
        WorkflowIntrinsicKind intrinsicKind,
        CancellationToken cancellationToken)
    {
        var value = await MaterializeRequiredInputAsync(
            WorkflowIntrinsicInputKeys.Value,
            startWorkItem,
            executable,
            node,
            intrinsicState,
            cancellationToken);
        var assigned = ReadOptionalString(value, WorkflowIntrinsicInputKeys.Value, intrinsicKind, node.ExecutableNodeId);
        var occurredAt = timeProvider.GetUtcNow();
        var workflowState = await workflowExecutionStateStore.FindAsync(startWorkItem.WorkflowExecutionId, cancellationToken)
            ?? throw new InvalidOperationException($"{intrinsicKind} intrinsic '{node.ExecutableNodeId}' references missing workflow execution '{startWorkItem.WorkflowExecutionId}'.");
        var setsCorrelation = intrinsicKind == WorkflowIntrinsicKind.SetCorrelationId;
        var changedWorkflow = workflowState with
        {
            CorrelationId = setsCorrelation ? assigned : workflowState.CorrelationId,
            SystemMetadata = setsCorrelation ? workflowState.SystemMetadata : ApplyInstanceName(workflowState.SystemMetadata, assigned)
        };
        var durableChanges = RuntimeWorkflowStateSeed.BuildIdentityChanges(
            startWorkItem.WorkflowExecutionId,
            setsCorrelation,
            setsCorrelation ? assigned : null,
            !setsCorrelation,
            setsCorrelation ? null : assigned,
            occurredAt);

        return await CompleteIntrinsicAsync(
            startWorkItem,
            startPayload,
            executable,
            node,
            intrinsicState,
            intrinsicKind,
            UnitResult(),
            OutcomeSelection.Unspecified,
            changedWorkflow,
            changedActivityOwner: null,
            metadataAdditions: null,
            cancellationToken,
            durableChanges);
    }

    /// <inheritdoc />
    async ValueTask<RuntimeStateChange<DurableValueState>> IWorkflowStateChangePreparer.PrepareOutputAsync(
        string workflowExecutionId, string invocationId, string name, ValueEnvelope value,
        DateTimeOffset occurredAt, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (value.Policy.Storage == DurableValueStorage.Custom)
            throw new InvalidOperationException("VF-ACT-005: Workflow output requires unavailable custom storage.");
        var encoded = await _externalEnvelopeStorage.RewriteAsync(new RuntimeExternalEnvelopeRewriteRequest(
            workflowExecutionId, $"step-output:{invocationId}:{Guid.NewGuid():N}", "Workflow output", value,
            ValueProtectionPolicy.InstanceInline, value.Policy), cancellationToken);
        return NewWorkflowOutputChange(workflowExecutionId, invocationId, name, encoded, occurredAt);
    }

    private async ValueTask<RuntimeCheckpointCommit> ExecuteSetOutputAsync(
        RuntimeSchedulerWorkItem startWorkItem,
        RuntimeStartActivityCommandPayload startPayload,
        WorkflowExecutable executable,
        ExecutableNode node,
        ActivityExecutionState intrinsicState,
        CancellationToken cancellationToken)
    {
        var nameBinding = node.InputBindings[WorkflowIntrinsicInputKeys.Name];
        ThrowIfWithheld(nameBinding);
        if (nameBinding.Source != RuntimeInputBindingSource.Literal || nameBinding.Literal is not { } nameLiteral)
            throw new InvalidOperationException($"SetOutput intrinsic '{node.ExecutableNodeId}' requires a literal output name.");
        var outputName = ReadRequiredString(nameLiteral, WorkflowIntrinsicInputKeys.Name, WorkflowIntrinsicKind.SetOutput, node.ExecutableNodeId);
        var workflowId = startWorkItem.WorkflowExecutionId;
        var workflow = await workflowExecutionStateStore.FindAsync(workflowId, cancellationToken)
            ?? throw new InvalidOperationException($"SetOutput intrinsic references missing workflow execution '{workflowId}'.");
        var runtimeView = await activityExecutionStateStore.ListAllAsync(workflowId, cancellationToken);
        var scoped = node.Descriptor.SchemaVersion == WorkflowIntrinsicDescriptorSchemas.ActivityOutput;
        var boundaryId = scoped
            ? RuntimeClosedScope.NearestBoundaryId(intrinsicState, runtimeView.ToDictionary(x => x.InvocationId, StringComparer.Ordinal))
              ?? throw new InvalidOperationException($"Set Output '{node.ExecutableNodeId}' has no enclosing activity invocation.")
            : null;
        var warnings = new ExecutionWarningCollector();
        var value = await MaterializeValueAsync(node.InputBindings[WorkflowIntrinsicInputKeys.Value], workflow, intrinsicState,
            executable, runtimeView, cancellationToken, validateAssignmentPayload: true, warnings: warnings,
            targetLabel: $"{(scoped ? "Activity" : "Workflow")} output '{outputName}'");
        intrinsicState = intrinsicState.WithWarnings(warnings.Warnings);
        var durableChange = boundaryId is null
            ? NewWorkflowOutputChange(workflowId, intrinsicState.InvocationId, outputName, value, timeProvider.GetUtcNow())
            : await NewBoundaryOutputChangeAsync(workflowId, boundaryId, node.Descriptor.Payload, outputName, value, cancellationToken);

        return await CompleteIntrinsicAsync(
            startWorkItem,
            startPayload,
            executable,
            node,
            intrinsicState,
            WorkflowIntrinsicKind.SetOutput,
            UnitResult(),
            OutcomeSelection.Unspecified,
            changedWorkflow: null,
            changedActivityOwner: null,
            metadataAdditions: null,
            cancellationToken,
            [durableChange]);
    }

    private async ValueTask<RuntimeStateChange<DurableValueState>> NewBoundaryOutputChangeAsync(
        string workflowId, string boundaryId, JsonElement descriptor,
        string outputName, ValueEnvelope value, CancellationToken cancellationToken)
    {
        var referenceKey = descriptor.GetProperty("referenceKey").GetString()!;
        ThrowIfWithheld(value, WorkflowIntrinsicInputKeys.Value);
        if (value.Presence == ValuePresence.ExplicitNull && !descriptor.GetProperty("isNullable").GetBoolean())
            throw new InvalidOperationException($"Activity output '{outputName}' does not accept null.");

        if (value.Policy.HidesValue() || value.Policy.RedactionMode is not null || value.Policy.RetentionPolicy is not null)
            throw new InvalidOperationException($"Activity output '{outputName}' cannot return a value whose protection policy its result contract does not preserve.");
        var driverKey = descriptor.GetProperty("storageDriverKey").GetString()!;
        var type = new RuntimeValueTypeDescriptor(value.Type.Alias, driverKey, descriptor.GetProperty("type"));
        var driver = (_storageDrivers ?? throw new InvalidOperationException("Activity outputs require a durable value storage driver registry.")).GetRequired(driverKey);
        var payload = value.ExternalReference is { } external
            ? await (externalPayloadStore ?? throw new InvalidOperationException($"Activity output '{outputName}' requires an external payload store."))
                .ReadAsync(external, cancellationToken)
            : value.InlineValue;
        var encoding = await driver.EncodeAsync(payload, type, cancellationToken);
        if (value.Policy.Storage == DurableValueStorage.External && encoding.Storage == DurableValueStorage.Inline)
            throw new InvalidOperationException($"Activity output '{outputName}' cannot store an external-only value inline.");
        var metadata = ActivityExecutionScopeValues.Metadata(boundaryId, ActivityExecutionScopeValues.OutputRole, referenceKey, driverKey);
        var id = ActivityExecutionScopeKeys.Output(boundaryId, referenceKey);
        var state = new DurableValueState(id, workflowId, id, type, DurableValueLifecycle.Instance, encoding.Storage,
            encoding.InlineValue, encoding.ExternalReference, boundaryId, timeProvider.GetUtcNow(), metadata);
        return new(id, RuntimeStateChangeOperation.Upsert, state, metadata);
    }

    private async ValueTask<RuntimeCheckpointCommit> ExecuteFinishAsync(
        RuntimeSchedulerWorkItem startWorkItem,
        RuntimeStartActivityCommandPayload startPayload,
        WorkflowExecutable executable,
        ExecutableNode node,
        ActivityExecutionState intrinsicState,
        CancellationToken cancellationToken)
    {
        var outcomeBinding = node.InputBindings[WorkflowIntrinsicInputKeys.Outcome];
        ThrowIfWithheld(outcomeBinding);
        string outcome;
        if (outcomeBinding.Source == RuntimeInputBindingSource.Literal)
        {
            if (outcomeBinding.Literal is not { } literal)
                throw new InvalidOperationException($"Finish intrinsic '{node.ExecutableNodeId}' requires a literal outcome key.");
            outcome = ReadRequiredString(literal, WorkflowIntrinsicInputKeys.Outcome, WorkflowIntrinsicKind.Finish, node.ExecutableNodeId);
        }
        else
        {
            // Spec 1248: a computed outcome names one outcome. Nothing routes on it, so any non-empty name finishes the
            // workflow; null is Done. Any other value throws, and the run stops at an incident with this message.
            var value = await MaterializeRequiredInputAsync(
                WorkflowIntrinsicInputKeys.Outcome, startWorkItem, executable, node, intrinsicState, cancellationToken);
            outcome = ReadComputedFinishOutcome(value, node);
        }

        var workflowState = await workflowExecutionStateStore.FindAsync(startWorkItem.WorkflowExecutionId, cancellationToken)
            ?? throw new InvalidOperationException($"Finish intrinsic '{node.ExecutableNodeId}' references missing workflow execution '{startWorkItem.WorkflowExecutionId}'.");
        var occurredAt = timeProvider.GetUtcNow();
        var changedWorkflow = RuntimeContainerScopeService.CloseRootFrame(workflowState with
        {
            Status = WorkflowExecutionStatus.Completed,
            SubStatus = null,
            CompletedAt = occurredAt
        });

        return await CompleteIntrinsicAsync(
            startWorkItem,
            startPayload,
            executable,
            node,
            intrinsicState,
            WorkflowIntrinsicKind.Finish,
            UnitResult(),
            OutcomeSelection.Named(outcome),
            changedWorkflow,
            changedActivityOwner: null,
            metadataAdditions: null,
            cancellationToken,
            durableValueChanges: null,
            terminatesWorkflow: true);
    }

    private async ValueTask<RuntimeCheckpointCommit> CompleteIntrinsicAsync(
        RuntimeSchedulerWorkItem startWorkItem,
        RuntimeStartActivityCommandPayload startPayload,
        WorkflowExecutable executable,
        ExecutableNode node,
        ActivityExecutionState intrinsicState,
        WorkflowIntrinsicKind intrinsicKind,
        ValueEnvelope? completionResult,
        OutcomeSelection selection,
        WorkflowExecutionState? changedWorkflow,
        ActivityExecutionState? changedActivityOwner,
        IReadOnlyDictionary<string, string>? metadataAdditions,
        CancellationToken cancellationToken,
        IReadOnlyCollection<RuntimeStateChange<DurableValueState>>? durableValueChanges = null,
        bool terminatesWorkflow = false,
        VariableFrameState? writtenRows = null)
    {
        var occurredAt = timeProvider.GetUtcNow();
        var outcomeNames = selection.ResolveNames();
        var completedMetadata = intrinsicState.Metadata.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
        completedMetadata[RuntimeMetadataKeys.StartReason] = startPayload.Reason;
        completedMetadata[RuntimeMetadataKeys.StartSchedulerWorkItemId] = startWorkItem.WorkItemId;
        var completion = completionResult is null
            ? null
            : new ActivityCompletion(
                intrinsicState.InvocationId,
                $"intrinsic:{intrinsicState.InvocationId}",
                completionResult,
                selection,
                occurredAt,
                $"intrinsic:{intrinsicKind}:1.0.0");
        var completedState = RuntimeContainerScopeService.CloseOwnedFrames(intrinsicState with
        {
            Status = ActivityExecutionStatus.Completed,
            StartedAt = occurredAt,
            CompletedAt = occurredAt,
            Attempts = intrinsicState.Attempts ?? [],
            Completion = completion,
            Metadata = RuntimeModelMetadata.Snapshot(completedMetadata)
        });
        var metadataValues = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [RuntimeMetadataKeys.SchedulerWorkItemId] = startWorkItem.WorkItemId,
            [RuntimeMetadataKeys.CommandId] = startWorkItem.CommandId,
            [RuntimeMetadataKeys.CheckpointReason] = intrinsicKind.ToString(),
            [RuntimeMetadataKeys.CheckpointRequirement] = RuntimeMetadataKeys.CheckpointRequirementMandatory,
            [RuntimeMetadataKeys.ActivityExecutionId] = intrinsicState.InvocationId,
            [RuntimeMetadataKeys.ExecutableNodeId] = node.ExecutableNodeId,
            [RuntimeMetadataKeys.ExecutableArtifactId] = executable.Identity.ArtifactId,
            [RuntimeMetadataKeys.ExecutableArtifactVersion] = executable.Identity.ArtifactVersion,
            [RuntimeMetadataKeys.ExecutableArtifactHash] = executable.Identity.ArtifactHash
        };
        foreach (var addition in metadataAdditions ?? new Dictionary<string, string>())
            metadataValues[addition.Key] = addition.Value;
        var metadata = RuntimeModelMetadata.Snapshot(metadataValues);
        var checkpointName = terminatesWorkflow ? RuntimeCheckpointNames.WorkflowCompleted : RuntimeCheckpointNames.IntrinsicCompleted;
        var checkpointId = $"checkpoint:{startWorkItem.WorkItemId}:{(terminatesWorkflow ? "workflow-completed" : "intrinsic")}:{intrinsicState.InvocationId}";
        // FR-025: the value a Set/Merge/Reduce wrote joins the write history as an inspection value, under the capture policy.
        var writtenFrames = new[] { changedWorkflow?.RootVariableFrame, changedActivityOwner?.VariableFrame, writtenRows }.OfType<VariableFrameState>().ToArray();
        var writeSnapshots = (completedState.VariableWrites ?? [])
            .Select(record => (Record: record, Frame: writtenFrames.FirstOrDefault(frame => StringComparer.Ordinal.Equals(frame.ScopeId, record.ScopeId))))
            .Where(item => item.Frame is not null && item.Frame.Values.ContainsKey(item.Record.VariableKey))
            .Select(item => Elsa.Workflows.Runtime.Services.ActivityExecutions.VariableWriteValueSnapshots.Build(
                _payloadCapturePolicy, startWorkItem.WorkflowExecutionId, intrinsicState.InvocationId, node.ExecutableNodeId,
                item.Record, item.Frame!.Values[item.Record.VariableKey], occurredAt))
            .ToArray();
        var inspection = await inspectionAccumulator.BuildProjectionWithSourceAsync(
            completedState,
            checkpointId,
            occurredAt,
            () => ActivityValueCaptureOrigin.FromWorkItem(startWorkItem),
            outcomeNames,
            valueSnapshots: writeSnapshots.Length == 0 ? null : writeSnapshots,
            metadata: metadata,
            cancellationToken: cancellationToken);
        var completionWorkItem = terminatesWorkflow
            ? null
            : NewCompletionWorkItem(startWorkItem, startPayload, completedState, outcomeNames, occurredAt);
        var activityChanges = new List<RuntimeStateChange<ActivityExecutionState>>
        {
            new(intrinsicState.InvocationId, RuntimeStateChangeOperation.Upsert, completedState, metadata)
        };
        if (changedActivityOwner is not null)
        {
            activityChanges.Add(new RuntimeStateChange<ActivityExecutionState>(
                changedActivityOwner.InvocationId,
                RuntimeStateChangeOperation.Upsert,
                changedActivityOwner,
                metadata));
        }

        var workflowChange = changedWorkflow is null
            ? null
            : new RuntimeStateChange<WorkflowExecutionState>(
                changedWorkflow.WorkflowExecutionId,
                RuntimeStateChangeOperation.Upsert,
                changedWorkflow with { UpdatedAt = occurredAt },
                metadata);
        return new RuntimeCheckpointCommit(
            CommitId: $"commit:{startWorkItem.WorkItemId}:intrinsic:{intrinsicState.InvocationId}",
            Checkpoint: new RuntimeCheckpoint(
                checkpointId,
                checkpointName,
                startWorkItem.WorkflowExecutionId,
                occurredAt,
                [intrinsicState.InvocationId],
                metadata),
            StateChanges: new RuntimeCheckpointStateChangeSet(
                workflowChange,
                scheduler: null,
                activityChanges,
                bookmarks: [],
                durableValues: durableValueChanges ?? [],
                incidents: [],
                operational: [],
                activityExecutionInspections:
                [
                    new RuntimeStateChange<ActivityExecutionInspectionProjection>(
                        intrinsicState.InvocationId,
                        RuntimeStateChangeOperation.Upsert,
                        inspection,
                        metadata)
                ]),
            PostCommitIntents: completionWorkItem is null
                ? []
                : [SchedulerWorkHandlerHelpers.NewEnqueueSchedulerWorkIntent(startWorkItem, intrinsicState.InvocationId, completionWorkItem, occurredAt)],
            Metadata: metadata);
    }

    private async ValueTask<ValueEnvelope> MaterializeRequiredInputAsync(
        string inputKey,
        RuntimeSchedulerWorkItem startWorkItem,
        WorkflowExecutable executable,
        ExecutableNode node,
        ActivityExecutionState intrinsicState,
        CancellationToken cancellationToken)
    {
        if (!node.InputBindings.TryGetValue(inputKey, out var binding))
            throw new InvalidOperationException($"{node.IntrinsicKind} intrinsic '{node.ExecutableNodeId}' has no '{inputKey}' binding.");
        var workflowState = await workflowExecutionStateStore.FindAsync(startWorkItem.WorkflowExecutionId, cancellationToken)
            ?? throw new InvalidOperationException($"{node.IntrinsicKind} intrinsic '{node.ExecutableNodeId}' references missing workflow execution '{startWorkItem.WorkflowExecutionId}'.");
        var runtimeView = await activityExecutionStateStore.ListAllAsync(startWorkItem.WorkflowExecutionId, cancellationToken);
        return await MaterializeValueAsync(binding, workflowState, intrinsicState, executable, runtimeView, cancellationToken);
    }

    private static ValueEnvelope UnitResult() => ValueEnvelope.Inline(
        new ValueTypeDescriptor("Elsa.Activities.Runtime.Core.Models.ActivityUnit"),
        JsonSerializer.SerializeToElement(ActivityUnit.Value, Elsa.Serialization.Core.JsonBaseline.Options),
        ValueProtectionPolicy.InstanceInline);

    // An intrinsic reads its inputs itself and never reaches activation, the only place a secret is resolved, so a secret
    // read or a literal standing for a withheld value has nothing for it to read. Checked on the binding, before any
    // (replaceable) binding resolver is consulted, so no resolver can hand an intrinsic a secret to persist.
    private static void ThrowIfWithheld(RuntimeInputBinding binding)
    {
        if (binding.Source == RuntimeInputBindingSource.SecretRead || binding.Literal?.Presence == ValuePresence.Withheld)
            throw SecretBindingDiagnostics.WithheldInputNotResolved(binding.InputName);
    }

    // A materialized value is withheld when its policy requires encryption (RuntimeExternalEnvelopeStorage): it holds no
    // value for the intrinsic to read or to write into workflow state, so it is refused by name before any read.
    private static void ThrowIfWithheld(ValueEnvelope value, string inputKey)
    {
        if (value.Presence == ValuePresence.Withheld)
            throw SecretBindingDiagnostics.WithheldInputNotResolved(inputKey);
    }

    /// <summary>The node metadata a display name is carried under, where the compiled node has one.</summary>
    private const string DisplayNameMetadataKey = "displayName";

    private static string ReadComputedFinishOutcome(ValueEnvelope value, ExecutableNode node)
    {
        ThrowIfWithheld(value, WorkflowIntrinsicInputKeys.Outcome);
        if (value.Presence is ValuePresence.ExplicitNull or ValuePresence.Absent ||
            value.InlineValue is { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
            return ActivityOutcomes.Done;
        if (value.InlineValue is { ValueKind: JsonValueKind.String } text && text.GetString() is { Length: > 0 } name)
            return name;
        // An Elsa 3 outcome is a collection, so a script often returns one name in a list; that list names one outcome.
        if (value.InlineValue is { ValueKind: JsonValueKind.Array } list && list.GetArrayLength() == 1 &&
            list[0] is { ValueKind: JsonValueKind.String } only && only.GetString() is { Length: > 0 } listed)
            return listed;
        var shown = value.InlineValue is { } inline ? inline.GetRawText() : "a value stored outside the workflow";
        var label = node.Metadata.GetValueOrDefault(DisplayNameMetadataKey) is { Length: > 0 } display ? $"'{display}' ({node.ExecutableNodeId})" : $"'{node.AuthoredActivityId}' ({node.ExecutableNodeId})";
        throw new InvalidOperationException(
            $"Finish node {label} computed {shown}, which is not one outcome name. Finish ends the workflow with one outcome: return a non-empty name, or null for Done.");
    }

    private static string ReadRequiredString(ValueEnvelope value, string inputKey, WorkflowIntrinsicKind kind, string nodeId) =>
        ReadOptionalString(value, inputKey, kind, nodeId) is { } text && !string.IsNullOrWhiteSpace(text)
            ? text
            : throw new InvalidOperationException($"{kind} intrinsic '{nodeId}' requires a non-blank string value.");

    private static string? ReadOptionalString(ValueEnvelope value, string inputKey, WorkflowIntrinsicKind kind, string nodeId)
    {
        ThrowIfWithheld(value, inputKey);
        if (value.Presence == ValuePresence.ExplicitNull)
            return null;
        if (value.Presence != ValuePresence.Present || value.InlineValue is not { ValueKind: JsonValueKind.String } json)
            throw new InvalidOperationException($"{kind} intrinsic '{nodeId}' requires a string or explicit null value.");
        var text = json.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static IReadOnlyDictionary<string, string> ApplyInstanceName(
        IReadOnlyDictionary<string, string> source,
        string? instanceName)
    {
        var metadata = source.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
        if (instanceName is null)
            metadata.Remove(RuntimeMetadataKeys.InstanceName);
        else
            metadata[RuntimeMetadataKeys.InstanceName] = instanceName;
        return RuntimeModelMetadata.Snapshot(metadata);
    }

    private static RuntimeStateChange<DurableValueState> NewWorkflowOutputChange(
        string workflowExecutionId,
        string activityExecutionId,
        string outputName,
        ValueEnvelope value,
        DateTimeOffset capturedAt)
    {
        // A durable output value has no withheld form: written without its payload, a parent would read it as absent.
        ThrowIfWithheld(value, WorkflowIntrinsicInputKeys.Value);
        var metadata = new Dictionary<string, string>(value.Policy.Metadata, StringComparer.Ordinal)
        {
            [RuntimeMetadataKeys.OutputName] = outputName
        };
        if (value.Policy.IsSensitive)
            metadata[RuntimeMetadataKeys.IsSensitive] = bool.TrueString;
        if (value.Policy.RequiresEncryption)
            metadata[RuntimeMetadataKeys.RequiresEncryption] = bool.TrueString;
        if (value.Policy.RedactionMode is not null)
            metadata[RuntimeMetadataKeys.RedactionMode] = value.Policy.RedactionMode;
        if (value.Policy.RetentionPolicy is not null)
            metadata[RuntimeMetadataKeys.RetentionPolicy] = value.Policy.RetentionPolicy;

        // Null has no external or custom payload. Keep its minimum policy separately from the physical JSON-null row.
        metadata.Remove(RuntimeMetadataKeys.NullMinimumStorage);
        var storage = value.Policy.Storage;
        if (value.Presence == ValuePresence.ExplicitNull && storage != DurableValueStorage.Inline)
        {
            storage = DurableValueStorage.Inline;
            metadata[RuntimeMetadataKeys.NullMinimumStorage] = value.Policy.Storage.ToString();
        }

        var valueId = $"{RuntimeWorkflowStateSeed.OutputValueIdPrefix}{outputName}";
        var durableValueId = $"durable-{valueId}";
        JsonElement? inline = value.Presence switch
        {
            ValuePresence.Present => value.InlineValue,
            ValuePresence.ExplicitNull =>
                JsonSerializer.SerializeToElement<object?>(null, Elsa.Serialization.Core.JsonBaseline.Options),
            _ => null
        };
        var state = new DurableValueState(
            durableValueId,
            workflowExecutionId,
            valueId,
            new RuntimeValueTypeDescriptor("alias", value.Type.Alias, JsonSerializer.SerializeToElement(value.Type, Elsa.Serialization.Core.JsonBaseline.Options)),
            value.Policy.Lifecycle,
            storage,
            inline,
            value.ExternalReference,
            activityExecutionId,
            capturedAt,
            RuntimeModelMetadata.Snapshot(metadata));
        return new RuntimeStateChange<DurableValueState>(
            durableValueId,
            RuntimeStateChangeOperation.Upsert,
            state,
            RuntimeModelMetadata.Snapshot(metadata));
    }

    private async ValueTask<ValueEnvelope> MaterializeValueAsync(
        RuntimeInputBinding binding,
        WorkflowExecutionState workflowState,
        ActivityExecutionState intrinsicState,
        WorkflowExecutable executable,
        IReadOnlyCollection<ActivityExecutionState> runtimeView,
        CancellationToken cancellationToken,
        bool validateAssignmentPayload = false,
        IExecutionWarningSink? warnings = null, string? targetLabel = null)
    {
        ThrowIfWithheld(binding);
        var durableValues = await durableValueStateStore.ListAllDurableValueStatesAsync(workflowState.WorkflowExecutionId, cancellationToken);
        var projections = RuntimeInputBindingStateProjection.ProjectAll(durableValues);
        var (visibleFrames, boundary) = BuildVisibleFrames(workflowState, intrinsicState, runtimeView, durableValues);
        var frameEnvelopes = ToAddressEnvelopes(visibleFrames);
        if (boundary is not null)
            RuntimeClosedScope.AliasWorkflowScope(visibleFrames[0], frameEnvelopes);
        // Below a closed activity execution scope the request inputs and root variables are the boundary's.
        var workflowInputEnvelopes = boundary is null
            ? projections.WorkflowInputEnvelopes
            : RuntimeClosedScope.InputEnvelopes(boundary, durableValues, executable);
        var rootVariableNames = boundary is null
            ? null
            : RuntimeInputBindingStateProjection.ProjectBoundaryVariableNames(durableValues, boundary.InvocationId);

        var context = new RuntimeInputBindingResolutionContext(
            workflowState.WorkflowExecutionId,
            intrinsicState.InvocationId,
            consumerInvocation: intrinsicState,
            runtimeView: runtimeView,
            executable: executable,
            workflowInputEnvelopes: workflowInputEnvelopes,
            variableEnvelopes: frameEnvelopes,
            visibleVariables: RuntimeContainerScopeService.ProjectReadableVariables(executable, visibleFrames, rootVariableNames),
            correlationId: projections.CorrelationId) { Warnings = warnings };
        if (binding.Selection is not null)
            return await MaterializeMemberAsync(binding, workflowState, intrinsicState, context, cancellationToken, targetLabel);

        var resolved = inputBindingResolver.Resolve(binding, context);
        if (resolved.Source == RuntimeInputBindingSource.Expression)
        {
            var expression = resolved.Expression
                ?? throw new InvalidOperationException($"Intrinsic '{intrinsicState.Execution.ExecutableNodeId}' resolved an expression without its portable definition.");
            if (binding.EffectivePolicy.Lifecycle == DurableValueLifecycle.None)
                throw new InvalidOperationException($"Intrinsic '{intrinsicState.Execution.ExecutableNodeId}' cannot persist transient expression input '{binding.InputName}'.");

            var evaluated = await _portableExpressionEvaluator.EvaluateAsync(
                expression,
                binding.TargetType,
                binding.EffectivePolicy,
                intrinsicState.Execution.ExecutableNodeId,
                binding.InputName,
                context,
                cancellationToken);
            var envelope = evaluated.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
                ? ValueEnvelope.Null(binding.TargetType, evaluated.EffectivePolicy)
                : ValueEnvelope.Inline(binding.TargetType, evaluated.Value, evaluated.EffectivePolicy);
            envelope = NormalizeTargetNull(binding, envelope, executable.ValuePolicies, warnings, targetLabel);
            if (validateAssignmentPayload)
                ValidateAssignmentPayload(binding, envelope, intrinsicState.Execution.ExecutableNodeId, warnings);
            return await ApplyStorageAsync(
                workflowState.WorkflowExecutionId,
                intrinsicState.InvocationId,
                binding.InputName,
                envelope,
                evaluated.EffectivePolicy,
                evaluated.EffectivePolicy,
                cancellationToken);
        }
        var source = resolved.Envelope
            ?? throw new InvalidOperationException($"Intrinsic '{intrinsicState.Execution.ExecutableNodeId}' resolved '{binding.InputName}' without its source value envelope.");
        if (source.Presence == ValuePresence.Absent)
            throw new InvalidOperationException($"Intrinsic '{intrinsicState.Execution.ExecutableNodeId}' cannot materialize an absent value.");
        // An intrinsic writes the value itself into workflow state, and a withheld value is not here to write.
        if (source.Presence == ValuePresence.Withheld)
            throw SecretBindingDiagnostics.WithheldBindingNotResolved(binding);
        if (source.Policy.Lifecycle == DurableValueLifecycle.None)
            throw new InvalidOperationException($"Intrinsic '{intrinsicState.Execution.ExecutableNodeId}' cannot persist transient source '{binding.InputName}'.");
        var combinedPolicy = ValuePolicyCombiner.Combine(
            binding.EffectivePolicy,
            source.Policy,
            $"Intrinsic input '{binding.InputName}' on node '{intrinsicState.Execution.ExecutableNodeId}'");

        // Null has no protected payload to inspect. Apply the target contract before storage can withhold a
        // substituted scalar; an encryption requirement never permits a null in a non-nullable target.
        if (source.Presence == ValuePresence.ExplicitNull)
        {
            var normalized = NormalizeTargetNull(binding, ValueEnvelope.Null(binding.TargetType, combinedPolicy), executable.ValuePolicies, warnings, targetLabel);
            return await ApplyStorageAsync(workflowState.WorkflowExecutionId, intrinsicState.InvocationId, binding.InputName,
                normalized, source.Policy, combinedPolicy, cancellationToken);
        }

        // Encryption-required values are withheld by storage without inspecting their payload.
        if (combinedPolicy.RequiresEncryption)
            return await ApplyStorageAsync(workflowState.WorkflowExecutionId, intrinsicState.InvocationId, binding.InputName,
                source.Retype(binding.TargetType), source.Policy, combinedPolicy, cancellationToken);

        var conversionSource = new ValueEnvelope(source.Type, source.Presence, source.InlineValue, source.ExternalReference, combinedPolicy);
        if (source.ExternalReference is not null &&
            (validateAssignmentPayload || HasExternalProjection(binding) || binding.ConversionPlan is { Operation: not ValueConversionOperation.Identity and not ValueConversionOperation.NullableCompatibility }))
        {
            if (externalPayloadStore is null)
                throw new InvalidOperationException($"Intrinsic input '{binding.InputName}' requires an IExternalPayloadStore for conversion.");
            JsonElement payload;
            try
            {
                payload = await externalPayloadStore.ReadAsync(source.ExternalReference, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                throw new InvalidOperationException($"External payload for intrinsic input '{binding.InputName}' could not be read.", exception);
            }
            if (HasExternalProjection(binding))
            {
                var path = ExternalProjectionPath(binding, executable);
                foreach (var segment in path.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (payload.ValueKind != JsonValueKind.Object || !TryGetProperty(payload, segment, out payload))
                        throw new InvalidOperationException($"External source path '{path}' for intrinsic input '{binding.InputName}' is unavailable.");
                }
            }
            conversionSource = payload.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
                ? ValueEnvelope.Null(source.Type, combinedPolicy)
                : ValueEnvelope.Inline(source.Type, payload.Clone(), combinedPolicy);
        }
        var combined = binding.ConversionPlan is null
            ? conversionSource.Retype(binding.TargetType)
            : _valueConversionExecutor.Convert(conversionSource, binding.ConversionPlan,
                // Assignment admission below validates the same target and owns its recorded diagnostics.
                validateAssignmentPayload ? null : diagnostic => ReportJsonConversion(diagnostic, binding.InputName, conversionSource.Policy, warnings));
        combined = NormalizeTargetNull(binding, combined, executable.ValuePolicies, warnings, targetLabel);
        if (validateAssignmentPayload)
            ValidateAssignmentPayload(binding, combined, intrinsicState.Execution.ExecutableNodeId, warnings);
        return await ApplyStorageAsync(
            workflowState.WorkflowExecutionId,
            intrinsicState.InvocationId,
            binding.InputName,
            combined,
            source.Policy,
            combinedPolicy,
            cancellationToken,
            source.ExternalReference?.StorageProfile);
    }

    /// <summary>
    /// A member read on an intrinsic input (#4078): the whole source is resolved as the whole-value read of its role
    /// is, the member selected, and a present member always validated against the destination before it is written,
    /// whether or not this input validates its whole-value payload. An intrinsic writes a value, so an absent member is
    /// always refused; a null member is written as null, as a whole-value null is.
    /// </summary>
    private async ValueTask<ValueEnvelope> MaterializeMemberAsync(
        RuntimeInputBinding binding,
        WorkflowExecutionState workflowState,
        ActivityExecutionState intrinsicState,
        RuntimeInputBindingResolutionContext context,
        CancellationToken cancellationToken, string? targetLabel)
    {
        var nodeId = intrinsicState.Execution.ExecutableNodeId;
        var (source, selected) = await RuntimeMemberRead.ReadAsync(binding, nodeId, inputBindingResolver, context, externalPayloadStore, cancellationToken);
        var combinedPolicy = ValuePolicyCombiner.Combine(
            binding.EffectivePolicy,
            source.Policy,
            $"Intrinsic input '{binding.InputName}' on node '{nodeId}'");
        ValueEnvelope value;
        switch (selected.Outcome)
        {
            case RuntimeReadSelectionOutcome.Absent:
                throw RuntimeReadSelectionException.Absent(binding, nodeId, selected.SegmentIndex);
            case RuntimeReadSelectionOutcome.NotAnObject:
                throw RuntimeReadSelectionException.NotAnObject(binding, nodeId, selected.SegmentIndex, selected.StoppedAt);
            case RuntimeReadSelectionOutcome.Null:
                value = ValueEnvelope.Null(binding.TargetType, combinedPolicy);
                break;
            default:
                if (inputValidator is null)
                    throw new InvalidOperationException($"Intrinsic member input '{binding.InputName}' on node '{nodeId}' requires an IWorkflowExecutableInputValidator.");
                var member = ValueEnvelope.Inline(binding.ConversionPlan?.SourceType ?? binding.TargetType, selected.Value, combinedPolicy);
                try
                {
                    // The mandatory assignment fit below records the target's diagnostics once.
                    value = binding.ConversionPlan is null ? member.Retype(binding.TargetType) : _valueConversionExecutor.Convert(member, binding.ConversionPlan, report: null);
                    ValidateAssignmentPayload(binding, value, nodeId, context.Warnings);
                }
                catch (Exception exception) when (RuntimeReadSelectionException.IsFitFailure(exception))
                {
                    throw RuntimeReadSelectionException.DoesNotFit(binding, nodeId, exception);
                }
                break;
        }

        value = NormalizeTargetNull(binding, value, context.Executable?.ValuePolicies ?? WorkflowValuePolicies.Off, context.Warnings, targetLabel);
        return await ApplyStorageAsync(
            workflowState.WorkflowExecutionId,
            intrinsicState.InvocationId,
            binding.InputName,
            value,
            source.Policy,
            combinedPolicy,
            cancellationToken,
            source.ExternalReference?.StorageProfile);
    }

    private static void ReportJsonConversion(Elsa.Serialization.Core.JsonConversionDiagnostic diagnostic, string input,
        ValueProtectionPolicy policy, IExecutionWarningSink? warnings)
    {
        var warning = ExecutionWarning.FromJsonConversion(diagnostic.Code, diagnostic.Path, diagnostic.TargetType, diagnostic.Converter, $"args.{input}");
        var protect = policy.IsSensitive || policy.RequiresEncryption || !string.IsNullOrWhiteSpace(policy.RedactionMode) || !string.IsNullOrWhiteSpace(policy.RetentionPolicy);
        warnings?.Report(protect ? warning.ProtectedForm! : warning);
    }

    private void ValidateAssignmentPayload(RuntimeInputBinding binding, ValueEnvelope value, string nodeId, IExecutionWarningSink? warnings)
    {
        if (value.Presence != ValuePresence.Present || value.Policy.RequiresEncryption ||
            value.Type is { CollectionKind: CollectionKind.Single } && TypeAliasConvention.IsAny(value.Type.Alias))
            return;
        var validator = inputValidator
            ?? throw new InvalidOperationException($"Intrinsic input '{binding.InputName}' on node '{nodeId}' requires an IWorkflowExecutableInputValidator.");
        // A collection of Any still has a shape to fit; Any resolves to its CLR type in the registry.
        var validationType = binding.TargetType.ToTypeReference();
        var contract = new WorkflowExecutableInputContract(WorkflowExecutableInputContract.CurrentVersion,
            [new WorkflowDeclaredInput(binding.InputName, validationType, isRequired: true)]);
        var validation = validator.Validate(contract,
            [new KeyValuePair<string, JsonElement>(binding.InputName, value.InlineValue!.Value)]);
        if (!validation.IsValid)
            throw new InvalidOperationException($"Intrinsic input '{binding.InputName}' on node '{nodeId}' does not match '{binding.TargetType.Alias}': " +
                string.Join(" ", validation.Findings.Select(finding => finding.Message)));
        var protect = value.Policy.IsSensitive || value.Policy.RequiresEncryption ||
                      !string.IsNullOrWhiteSpace(value.Policy.RedactionMode) || !string.IsNullOrWhiteSpace(value.Policy.RetentionPolicy);
        foreach (var warning in validation.Warnings)
            warnings?.Report(protect ? warning.ProtectedForm ?? warning : warning);
    }

    private ValueEnvelope NormalizeTargetNull(RuntimeInputBinding binding, ValueEnvelope value,
        WorkflowValuePolicies policies, IExecutionWarningSink? warnings, string? targetLabel) =>
        NullPolicyDefaults.NormalizeNull(value, NullPolicyDefaults.AcceptsNull(binding.TargetType.ToTypeReference(), _typeRegistry, _typeDescriptors),
            policies, targetLabel ?? $"Intrinsic input '{binding.InputName}'", _typeRegistry, warnings);

    private static bool HasExternalProjection(RuntimeInputBinding binding) =>
        binding.Source == RuntimeInputBindingSource.WorkflowRequest && !string.IsNullOrWhiteSpace(binding.WorkflowRequest!.Path) ||
        binding.Source == RuntimeInputBindingSource.ActivityResult && binding.ActivityResult!.ProjectionKey != "$result";

    private static string ExternalProjectionPath(RuntimeInputBinding binding, WorkflowExecutable executable)
    {
        if (binding.Source == RuntimeInputBindingSource.WorkflowRequest)
        {
            var reference = binding.WorkflowRequest!;
            var segments = reference.Path!.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var offset = segments.Length > 0 && StringComparer.OrdinalIgnoreCase.Equals(segments[0], reference.MemberKey) ? 1 : 0;
            return string.Join('.', segments.Skip(offset));
        }
        var result = binding.ActivityResult!;
        return executable.NodesById.GetValueOrDefault(result.ProducerExecutableNodeId)?.ActivityContract?.Result.Projections.GetValueOrDefault(result.ProjectionKey)?.Path
            ?? throw new InvalidOperationException($"Intrinsic input '{binding.InputName}' requires a pinned result projection '{result.ProjectionKey}'.");
    }

    private static bool TryGetProperty(JsonElement value, string name, out JsonElement property)
    {
        if (value.TryGetProperty(name, out property))
            return true;
        foreach (var candidate in value.EnumerateObject())
        {
            if (StringComparer.OrdinalIgnoreCase.Equals(candidate.Name, name))
            {
                property = candidate.Value;
                return true;
            }
        }
        property = default;
        return false;
    }

    private async ValueTask<ValueEnvelope> ApplyStorageAsync(
        string workflowExecutionId,
        string invocationId,
        string valueName,
        ValueEnvelope value,
        ValueProtectionPolicy sourcePolicy,
        ValueProtectionPolicy effectivePolicy,
        CancellationToken cancellationToken,
        string? fallbackStorageProfile = null)
    {
        return await _externalEnvelopeStorage.RewriteAsync(
            new RuntimeExternalEnvelopeRewriteRequest(
                workflowExecutionId,
                $"intrinsic:{invocationId}:value:{valueName}",
                $"Intrinsic value '{valueName}'",
                value,
                sourcePolicy,
                effectivePolicy,
                fallbackStorageProfile),
            cancellationToken);
    }

    private static FrameOwner ResolveVisibleFrame(
        WorkflowExecutionState workflowState,
        ActivityExecutionState intrinsicState,
        IReadOnlyCollection<ActivityExecutionState> runtimeView,
        string declaringScopeId)
    {
        var ancestors = new List<ActivityExecutionState>();
        var byId = runtimeView.ToDictionary(state => state.InvocationId, StringComparer.Ordinal);
        var ancestorId = intrinsicState.ParentActivityExecutionId;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (ancestorId is not null && visited.Add(ancestorId) && byId.TryGetValue(ancestorId, out var ancestor))
        {
            ancestors.Add(ancestor);
            ancestorId = ancestor.ParentActivityExecutionId;
        }

        // Inside a closed activity execution scope nothing above the boundary is a write target, and the
        // workflow root frame is not visible. The boundary's own variables are its rows (ExecuteBoundaryVariableWriteAsync).
        var boundaryIndex = ancestors.FindIndex(RuntimeClosedScope.IsClosedBoundary);
        var insideClosedScope = boundaryIndex >= 0;
        if (insideClosedScope)
            ancestors = ancestors.Take(boundaryIndex).ToList();

        var activityOwner = ancestors.FirstOrDefault(state =>
            state.VariableFrame is { Status: VariableFrameStatus.Active } frame &&
            StringComparer.Ordinal.Equals(frame.ScopeId, declaringScopeId));
        if (activityOwner?.VariableFrame is { } activityFrame)
            return new FrameOwner(activityFrame, WorkflowOwned: false, activityOwner);

        var readOnlyIteration = ancestors
            .Select(state => state.IterationVariableFrame)
            .Append(intrinsicState.IterationVariableFrame)
            .FirstOrDefault(frame => frame is { Status: VariableFrameStatus.Active } &&
                                     StringComparer.Ordinal.Equals(frame.ScopeId, declaringScopeId));
        if (readOnlyIteration is not null)
            throw new InvalidOperationException($"Iteration variable scope '{declaringScopeId}' is read-only and cannot be targeted by a Set, merge, or reduce intrinsic.");

        if (!insideClosedScope &&
            workflowState.RootVariableFrame is { Status: VariableFrameStatus.Active } root &&
            StringComparer.Ordinal.Equals(root.ScopeId, declaringScopeId))
            return new FrameOwner(root, WorkflowOwned: true, ActivityOwner: null);

        throw new InvalidOperationException(
            $"Variable scope '{declaringScopeId}' is not visible to intrinsic execution '{intrinsicState.InvocationId}'.");
    }

    private static (List<VariableFrameState> Frames, ActivityExecutionState? ClosedScopeBoundary) BuildVisibleFrames(
        WorkflowExecutionState workflowState,
        ActivityExecutionState intrinsicState,
        IReadOnlyCollection<ActivityExecutionState> runtimeView,
        IReadOnlyCollection<DurableValueState> durableValues)
    {
        var byId = runtimeView.ToDictionary(state => state.InvocationId, StringComparer.Ordinal);
        var ancestors = new Stack<ActivityExecutionState>();
        var ancestorId = intrinsicState.ParentActivityExecutionId;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (ancestorId is not null && visited.Add(ancestorId) && byId.TryGetValue(ancestorId, out var ancestor))
        {
            ancestors.Push(ancestor);
            ancestorId = ancestor.ParentActivityExecutionId;
        }

        // The same closed-scope rule as RuntimeContainerScopeService.BuildVisibleFramesAsync.
        var chain = ancestors.ToList();
        var boundaryIndex = RuntimeClosedScope.IndexOfNearest(chain);
        var boundary = boundaryIndex < 0 ? null : chain[boundaryIndex];
        var ordered = new List<VariableFrameState>();
        if (boundary is not null)
            ordered.Add(RuntimeClosedScope.CreateFrame(boundary, durableValues));
        else if (workflowState.RootVariableFrame is { Status: VariableFrameStatus.Active } root)
            ordered.Add(root);

        foreach (var ancestor in chain.Skip(boundaryIndex + 1))
        {
            if (ancestor.IterationVariableFrame is { Status: VariableFrameStatus.Active } iteration)
                ordered.Add(iteration);
            if (ancestor.VariableFrame is { Status: VariableFrameStatus.Active } frame)
                ordered.Add(frame);
        }

        if (intrinsicState.IterationVariableFrame is { Status: VariableFrameStatus.Active } currentIteration)
            ordered.Add(currentIteration);

        return (ordered, boundary);
    }

    private static Dictionary<RuntimeVariableValueAddress, ValueEnvelope> ToAddressEnvelopes(
        IReadOnlyList<VariableFrameState> orderedFrames)
    {
        var values = new Dictionary<RuntimeVariableValueAddress, ValueEnvelope>();
        foreach (var frame in orderedFrames)
        foreach (var (key, value) in frame.Values)
            values[new RuntimeVariableValueAddress(frame.ScopeId, key)] = value;
        return values;
    }

    private static void ValidateAssignment(
        VariableFrameState frame,
        string variableKey,
        RuntimeInputBinding binding,
        ValueEnvelope value,
        string nodeId)
    {
        if (!frame.Values.TryGetValue(variableKey, out var current))
            throw new InvalidOperationException($"Set intrinsic '{nodeId}' targets undeclared variable '{variableKey}' in frame '{frame.FrameId}'.");
        if ((!TypeAliasConvention.IsAny(current.Type.Alias) && !SameType(current.Type, binding.TargetType)) ||
            !SameType(binding.TargetType, value.Type))
            throw new InvalidOperationException($"Set intrinsic '{nodeId}' value type '{value.Type.Alias}' does not match variable '{variableKey}' type '{current.Type.Alias}'.");
        if (!value.Policy.Satisfies(current.Policy))
            throw new InvalidOperationException($"Set intrinsic '{nodeId}' would downgrade the protection policy of variable '{variableKey}'.");
    }

    private static bool SameType(ValueTypeDescriptor left, ValueTypeDescriptor right) =>
        StringComparer.Ordinal.Equals(left.Alias, right.Alias) &&
        left.CollectionKind == right.CollectionKind &&
        left.SchemaVersion == right.SchemaVersion &&
        Elsa.Serialization.Core.JsonCanonicalForm.Equals(left.Schema, right.Schema);

    private static RuntimeSchedulerWorkItem NewCompletionWorkItem(
        RuntimeSchedulerWorkItem startWorkItem,
        RuntimeStartActivityCommandPayload startPayload,
        ActivityExecutionState completedState,
        IReadOnlyCollection<string> outcomeNames,
        DateTimeOffset occurredAt)
    {
        var payload = new RuntimeCompleteActivityCommandPayload(
            startPayload.PinnedExecutable,
            startPayload.ExecutableNodeId,
            startPayload.ActivityExecutionId,
            completedState.ParentActivityExecutionId,
            completedState.BranchId,
            outcomeNames,
            RuntimeCompleteActivityCommandPayload.ActivityInvocationCompletedReason);
        return new RuntimeSchedulerWorkItem(
            $"{startWorkItem.WorkItemId}:complete:{startPayload.ActivityExecutionId}",
            startWorkItem.WorkflowExecutionId,
            $"{startWorkItem.CommandId}:complete:{startPayload.ActivityExecutionId}",
            WorkflowExecutionCommandKind.CompleteActivity,
            startWorkItem.EnvelopeId,
            $"{startWorkItem.IdempotencyKey}:complete:{startPayload.ActivityExecutionId}",
            occurredAt,
            occurredAt,
            startWorkItem.Sequence is { } sequence ? sequence + 1 : null,
            JsonSerializer.SerializeToElement(payload, Elsa.Serialization.Core.JsonBaseline.Options),
            startWorkItem.CommandMetadata,
            startWorkItem.EnvelopeMetadata);
    }

    private sealed record FrameOwner(
        VariableFrameState Frame,
        bool WorkflowOwned,
        ActivityExecutionState? ActivityOwner);
}
