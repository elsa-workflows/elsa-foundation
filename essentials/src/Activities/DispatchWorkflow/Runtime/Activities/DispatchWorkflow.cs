extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Activities.DispatchWorkflow.Runtime.Configuration;
using Elsa.Activities.DispatchWorkflow.Runtime.Constants;
using Elsa.Activities.DispatchWorkflow.Runtime.Models;
using Elsa.Activities.DispatchWorkflow.Runtime.Services;
using Elsa.Activities.Runtime.Core;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.Options;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.DispatchWorkflow.Runtime.Activities;

/// <summary>
/// Dispatches a Published workflow executable as a child execution. A literal target is the executable pinned when the
/// parent was published; a target given by an expression is the workflow published when the step runs (spec 1255).
/// </summary>
[
    ActivityOutcome(DispatchWorkflowOutcomes.Dispatched),
    ActivityOutcome(DispatchWorkflowOutcomes.Completed),
    ActivityOutcome(DispatchWorkflowOutcomes.Faulted),
    ActivityOutcome(DispatchWorkflowOutcomes.Cancelled),
    ActivityOutcome(DispatchWorkflowOutcomes.DispatchFailed)
]
// Every completion selects Dispatched or the child's terminal outcome, so the set needs no Done (spec 1208 FR-002b).
[SelectsOutcomeOnEveryCompletion]
// The chosen id is kept in the dispatch record, for a literal and for an expression alike (spec 1255 FR-012).
[RefusesSecretBinding(nameof(WorkflowDefinitionId), SecretBindingRefusalReason.PersistedByActivity)]
[RefusesSecretBinding(nameof(Inputs), SecretBindingRefusalReason.PersistedByActivity)]
[RefusesSecretBinding(nameof(CorrelationId), SecretBindingRefusalReason.PersistedByActivity)]
[Activity("Elsa.DispatchWorkflow", Icon = "SendToBack")]
public sealed partial class DispatchWorkflow :
    StatefulActivity<DispatchWorkflowActivityResult, DispatchWorkflowState, WorkflowDispatchParentResumePayload>, Contracts.IStatefulActivity
{
    private readonly LegacyServices? _legacy;
    private LegacyServices Legacy => _legacy ?? throw new InvalidOperationException("The legacy Dispatch Workflow host was not composed.");

    public DispatchWorkflow(IWorkflowExecutableStore executableStore, IWorkflowExecutableSourceReferenceStore sourceReferenceStore,
        IWorkflowExecutionStateStore workflowExecutionStateStore, IActivityExecutionStateStore activityExecutionStateStore,
        IWorkflowExecutableInputValidator inputValidator, IWorkflowDispatchStager dispatchStager, IOptions<DispatchWorkflowOptions> options,
        TimeProvider timeProvider) =>
        _legacy = new(executableStore, sourceReferenceStore, workflowExecutionStateStore, activityExecutionStateStore,
            inputValidator, dispatchStager, options, timeProvider);

    private DispatchWorkflow() { }

    internal static Contracts.IStatefulActivity ForKernel() => new DispatchWorkflow();

    private sealed record LegacyServices(IWorkflowExecutableStore ExecutableStore, IWorkflowExecutableSourceReferenceStore SourceReferenceStore,
        IWorkflowExecutionStateStore WorkflowExecutionStateStore, IActivityExecutionStateStore ActivityExecutionStateStore,
        IWorkflowExecutableInputValidator InputValidator, IWorkflowDispatchStager DispatchStager, IOptions<DispatchWorkflowOptions> Options,
        TimeProvider TimeProvider);

    private static readonly JsonSerializerOptions SerializerOptions = new(Elsa.Serialization.Core.JsonBaseline.Options);
    public const string ActivityType = DispatchWorkflowConstants.ActivityType;

    [ActivityInput(
        Key = nameof(WorkflowDefinitionId),
        Order = 0,
        UIHint = ActivityInputUIHints.Dropdown,
        OptionsProvider = DispatchWorkflowConstants.WorkflowDefinitionOptionsKey,
        Description = DispatchWorkflowDiagnostics.ComputedTargetFieldNote)]
    [Contracts.ActivityInput(WorkflowReference = true)]
    [Required]
    public string WorkflowDefinitionId { get; set; } = null!;

    [ActivityInput(Key = nameof(Inputs), Order = 10)]
    [Contracts.ActivityInput]
    public IReadOnlyDictionary<string, JsonElement>? Inputs { get; set; }

    [ActivityInput(Key = nameof(WaitForCompletion), Order = 20, DefaultValue = "false", DefaultSyntax = "Literal")]
    [Contracts.ActivityInput]
    public bool WaitForCompletion { get; set; }

    [ActivityInput(Key = nameof(CorrelationId), Order = 40)]
    [Contracts.ActivityInput]
    public string? CorrelationId { get; set; }

    protected override async ValueTask<ActivityTransition<DispatchWorkflowActivityResult, DispatchWorkflowState>> ExecuteAsync(
        ActivityExecutionContext context)
    {
        var activityState = await Legacy.ActivityExecutionStateStore.FindAsync(
            context.WorkflowExecutionId,
            context.InvocationId,
            context.CancellationToken)
            ?? throw new InvalidOperationException(
                $"DispatchWorkflow activity invocation '{context.InvocationId}' was not found.");
        if (!StringComparer.Ordinal.Equals(activityState.Execution.ExecutableNodeId, context.ExecutableNodeId))
            throw new InvalidOperationException("DispatchWorkflow activity invocation does not match its executable node.");

        var parent = await Legacy.WorkflowExecutionStateStore.FindAsync(context.WorkflowExecutionId, context.CancellationToken)
            ?? throw new InvalidOperationException($"DispatchWorkflow parent execution '{context.WorkflowExecutionId}' was not found.");
        var parentExecutable = await Legacy.ExecutableStore.FindAsync(parent.PinnedExecutable.ArtifactId, context.CancellationToken)
            ?? throw new InvalidOperationException("DispatchWorkflow parent executable is no longer available.");
        if (!StringComparer.Ordinal.Equals(parentExecutable.Identity.ArtifactHash, parent.PinnedExecutable.ArtifactHash))
            throw new InvalidOperationException("DispatchWorkflow parent executable identity is inconsistent.");
        if (!parentExecutable.NodesById.TryGetValue(context.ExecutableNodeId, out var executableNode))
            throw new InvalidOperationException("DispatchWorkflow executable node is no longer available.");
        DispatchWorkflowPin pin;
        WorkflowExecutable childExecutable;
        var resolvedAtRunTime = false;
        if (executableNode.Metadata.TryGetValue(DispatchWorkflowConstants.PinnedTargetMetadataKey, out var serializedPin))
        {
            if (string.IsNullOrWhiteSpace(WorkflowDefinitionId))
                throw new InvalidOperationException("DispatchWorkflow requires a nonblank WorkflowDefinitionId.");
            pin = JsonSerializer.Deserialize<DispatchWorkflowPin>(serializedPin, SerializerOptions)
                ?? throw new InvalidOperationException("DispatchWorkflow child executable pin is invalid.");
            ValidatePin(pin, WorkflowDefinitionId.Trim());

            childExecutable = await Legacy.ExecutableStore.FindAsync(pin.Executable.ArtifactId, context.CancellationToken)
                ?? throw new InvalidOperationException("DispatchWorkflow pinned child executable is no longer available.");
            if (!StringComparer.Ordinal.Equals(childExecutable.Identity.ArtifactHash, pin.Executable.ArtifactHash))
                throw new InvalidOperationException("DispatchWorkflow pinned child executable identity is inconsistent.");
        }
        else if (executableNode.Metadata.TryGetValue(DispatchWorkflowConstants.ComputedTargetMetadataKey, out var computed) &&
                 StringComparer.Ordinal.Equals(computed, DispatchWorkflowConstants.ComputedTargetMetadataValue))
        {
            // Spec 1255 FR-004, FR-005: the workflow published when the step runs, under the rule publication applies to a
            // literal target. A target that fails it faults the step before anything is staged (FR-008).
            if (string.IsNullOrWhiteSpace(WorkflowDefinitionId))
                return Fault(DispatchTargetFaults.NoId());
            var definitionId = WorkflowDefinitionId.Trim();
            var resolution = await DispatchTargetResolver.ResolveAsync(
                await DispatchTargetResolver.ListCandidatesAsync(
                    Legacy.SourceReferenceStore, parent.TenantId, definitionId, Legacy.TimeProvider.GetUtcNow(), context.CancellationToken),
                Legacy.ExecutableStore,
                context.CancellationToken);
            if (resolution.Refusal is DispatchTargetRefusal.MissingExecutable or DispatchTargetRefusal.InconsistentExecutable)
                throw new InvalidOperationException("DispatchWorkflow chosen child executable is unavailable or inconsistent with its publication.");
            if (resolution.Refusal is { } refusal)
                return Fault(DispatchTargetFaults.NotEligible(refusal, definitionId));

            childExecutable = resolution.Executable!;
            pin = new DispatchWorkflowPin(childExecutable.Identity, WorkflowExecutableSourceProvenance.From(resolution.Source!));
            resolvedAtRunTime = true;
        }
        else
        {
            throw new InvalidOperationException("DispatchWorkflow requires an exact child executable pin created during parent publication.");
        }

        var inputContract = childExecutable.InputContract;
        if (inputContract is null || inputContract.Version != WorkflowExecutableInputContract.CurrentVersion)
            throw new InvalidOperationException("DispatchWorkflow pinned child executable does not carry a supported input contract.");

        var maxNestingDepth = Legacy.Options.Value.MaxNestingDepth;
        DispatchWorkflowOptions.ValidateMaxNestingDepth(maxNestingDepth, nameof(DispatchWorkflowOptions.MaxNestingDepth));
        int childNestingDepth;
        try
        {
            childNestingDepth = checked(parent.DispatchNestingDepth + 1);
        }
        catch (OverflowException exception)
        {
            throw new InvalidOperationException("DispatchWorkflow nesting depth is invalid.", exception);
        }
        if (childNestingDepth > maxNestingDepth)
        {
            throw new InvalidOperationException(
                $"DispatchWorkflow child nesting depth {childNestingDepth} exceeds the configured maximum of {maxNestingDepth}.");
        }
        var partition = parent.Partition
            ?? throw new InvalidOperationException("DispatchWorkflow requires the parent execution's durable partition snapshot.");
        var parentAuthority = parent.Authority
            ?? throw new InvalidOperationException("DispatchWorkflow requires the parent execution's durable authority snapshot.");
        var childAuthority = new WorkflowExecutionAuthoritySnapshot(
            context.WorkflowExecutionId,
            parentAuthority.RootInitiator,
            parentAuthority.Metadata);
        var correlationId = string.IsNullOrWhiteSpace(CorrelationId)
            ? parent.CorrelationId
            : CorrelationId.Trim();
        var inputs = Inputs ?? new Dictionary<string, JsonElement>();
        var inputValidation = Legacy.InputValidator.Validate(
            inputContract,
            inputs, childExecutable.ValuePolicies);
        if (!inputValidation.IsValid)
        {
            throw new InvalidOperationException(
                "DispatchWorkflow inputs are invalid: " +
                string.Join(" ", inputValidation.Findings.Select(finding => finding.Message)));
        }
        var jsonInputs = inputValidation.NormalizedInputs;
        var identity = new WorkflowDispatchIdentity(context.WorkflowExecutionId, context.InvocationId);
        // Wait mode needs the durable invoke event time for replay stability. Fire-and-forget retains its
        // established wall-clock timestamp contract.
        var now = WaitForCompletion
            ? activityState.Attempts?.SingleOrDefault(attempt => StringComparer.Ordinal.Equals(attempt.AttemptId, context.AttemptId))?.StartedAt
              ?? throw new InvalidOperationException("DispatchWorkflow wait mode requires a durable activity attempt timestamp.")
            : Legacy.TimeProvider.GetUtcNow();
        var provenance = pin.Source
            ?? throw new InvalidOperationException("DispatchWorkflow child executable pin does not carry source provenance.");
        var dispatchNodeId = context.ExecutableNodeId;
        var hasRetainedEdge = parentExecutable.Dependencies.Any(dependency =>
                StringComparer.Ordinal.Equals(dependency.ArtifactId, pin.Executable.ArtifactId) &&
                StringComparer.Ordinal.Equals(dependency.ArtifactHash, pin.Executable.ArtifactHash) &&
                dependency.DispatchNodeIds.Contains(dispatchNodeId, StringComparer.Ordinal));
        var dispatchMode = WaitForCompletion
            ? WorkflowDispatchMode.WaitForCompletion
            : WorkflowDispatchMode.FireAndForget;
        var dispatchMetadata = new Dictionary<string, string>
        {
            ["runtime.sourceReferenceId"] = provenance.SourceReferenceId
        };
        // Spec 1255 FR-007: the record this step commits is what authorizes the start of the executable it chose, and what
        // keeps that executable until the child has started, also when the workflow is published again meanwhile.
        if (resolvedAtRunTime)
            dispatchMetadata[RuntimeMetadataKeys.DispatchTargetResolvedAtRunTime] = "true";
        WorkflowDispatchLifecycle.SetEffectiveCancellationPolicy(
            dispatchMetadata,
            dispatchMode,
            // A waited child is always cancelled with its parent; no author sets this.
            cancelChildOnParentCancellation: true);
        var control = await WorkflowDispatchControlPolicy.AdmitAsync(activityState, parentExecutable,
            Legacy.ActivityExecutionStateStore, WaitForCompletion, context.CancellationToken);
        if (control is not null)
        {
            dispatchMetadata[RuntimeMetadataKeys.ChildControlConsumerKey] = control.Key;
            dispatchMetadata[RuntimeMetadataKeys.ChildControlConsumerVersion] = control.Version.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        var record = new WorkflowDispatchRecord(
            dispatchId: identity.DispatchId,
            parentWorkflowExecutionId: context.WorkflowExecutionId,
            parentActivityExecutionId: context.InvocationId,
            childWorkflowExecutionId: identity.ChildWorkflowExecutionId,
            childExecutable: pin.Executable,
            childSource: provenance,
            mode: dispatchMode,
            status: WorkflowDispatchStatus.Pending,
            correlationId: correlationId,
            tenantId: parent.TenantId,
            partition: partition,
            runKind: parent.RunKind,
            authority: childAuthority,
            inputDescriptors: jsonInputs.Select(item => new WorkflowDispatchInputDescriptor(item.Key, DescribeType(item.Value))).ToArray(),
            createdAt: now,
            updatedAt: now,
            metadata: dispatchMetadata,
            dispatchNestingDepth: childNestingDepth,
            testScope: parent.TestScope);
        var startPayload = new WorkflowDispatchStartPayload(
            identity.DispatchId,
            context.WorkflowExecutionId,
            context.InvocationId,
            identity.ChildWorkflowExecutionId,
            pin.Executable,
            hasRetainedEdge ? null : provenance,
            jsonInputs,
            correlationId,
            parent.TenantId,
            partition,
            parent.RunKind,
            childAuthority,
            hasRetainedEdge ? parent.PinnedExecutable : null,
            hasRetainedEdge ? dispatchNodeId : null,
            childNestingDepth,
            parent.TestScope);
        var startIntent = new RuntimePostCommitIntent(
            intentId: identity.StartIntentId,
            workflowExecutionId: context.WorkflowExecutionId,
            kind: DispatchWorkflowConstants.StartChildIntentKind,
            recordedAt: now,
            activityExecutionId: context.InvocationId,
            idempotencyKey: identity.StartIdempotencyKey,
            payload: JsonSerializer.SerializeToElement(startPayload, SerializerOptions),
            metadata: new Dictionary<string, string> { [RuntimeMetadataKeys.DispatchId] = identity.DispatchId });

        var waitBookmark = WaitForCompletion
            ? new ActivityBookmarkRequest(
                bookmarkId: identity.WaitBookmarkId,
                resumeTargetId: DispatchWorkflowConstants.CompletionResumeTargetId,
                stimulusType: DispatchWorkflowConstants.WaitStimulusType,
                stimulusHash: identity.WaitStimulusHash,
                expiresAt: null,
                metadata: new Dictionary<string, string> { [RuntimeMetadataKeys.DispatchId] = identity.DispatchId })
            : null;

        Legacy.DispatchStager.StageWorkflowDispatch(waitBookmark is null
            ? new WorkflowDispatchCheckpointRequest(record, startIntent)
            : new WorkflowDispatchCheckpointRequest(
                record,
                startIntent,
                waitBookmark,
                DispatchWorkflowConstants.CompletionResumeTargetId,
                DispatchWorkflowConstants.WaitStimulusType));
        if (!WaitForCompletion)
        {
            return Complete(
                new DispatchWorkflowActivityResult(identity.ChildWorkflowExecutionId, DispatchWorkflowOutcomes.Dispatched, Output: null, Terminal: null),
                DispatchWorkflowOutcomes.Dispatched);
        }

        var registration = new ActivityTriggerRegistration<WorkflowDispatchParentResumePayload>(
            DispatchWorkflowConstants.CompletionResumeTargetId,
            DispatchWorkflowConstants.WaitStimulusType,
            identity.WaitStimulusHash,
            metadata: new Dictionary<string, string> { [RuntimeMetadataKeys.DispatchId] = identity.DispatchId });
        return Suspend(new DispatchWorkflowState(identity.ChildWorkflowExecutionId), [registration]);
    }

    [ResumeTarget(DispatchWorkflowConstants.CompletionResumeTargetId)]
    protected override ValueTask<ActivityTransition<DispatchWorkflowActivityResult, DispatchWorkflowState>> ResumeAsync(
        ActivityResumeContext<DispatchWorkflowState, WorkflowDispatchParentResumePayload> context)
    {
        var payload = context.Trigger;
        var identity = new WorkflowDispatchIdentity(context.WorkflowExecutionId, context.InvocationId);
        if (!StringComparer.Ordinal.Equals(context.State.ChildWorkflowExecutionId, identity.ChildWorkflowExecutionId) ||
            !StringComparer.Ordinal.Equals(context.RegistrationId, identity.WaitBookmarkId) ||
            !StringComparer.Ordinal.Equals(payload.ParentWorkflowExecutionId, context.WorkflowExecutionId) ||
            !StringComparer.Ordinal.Equals(payload.ParentActivityExecutionId, context.InvocationId) ||
            !StringComparer.Ordinal.Equals(payload.DispatchId, identity.DispatchId) ||
            !StringComparer.Ordinal.Equals(payload.ChildWorkflowExecutionId, identity.ChildWorkflowExecutionId) ||
            !StringComparer.Ordinal.Equals(payload.BookmarkId, identity.WaitBookmarkId) ||
            !StringComparer.Ordinal.Equals(payload.StimulusType, DispatchWorkflowConstants.WaitStimulusType) ||
            !StringComparer.Ordinal.Equals(payload.StimulusHash, identity.WaitStimulusHash) ||
            !DispatchWorkflowResult.SupportsParentResume(payload.Result.Status))
        {
            throw new InvalidOperationException("DispatchWorkflow completion resume payload does not match the current activity execution.");
        }

        var outcome = payload.Result.Status switch
        {
            WorkflowDispatchStatus.Completed => DispatchWorkflowOutcomes.Completed,
            WorkflowDispatchStatus.Faulted => DispatchWorkflowOutcomes.Faulted,
            WorkflowDispatchStatus.Cancelled => DispatchWorkflowOutcomes.Cancelled,
            WorkflowDispatchStatus.DispatchFailed => DispatchWorkflowOutcomes.DispatchFailed,
            _ => throw new InvalidOperationException("DispatchWorkflow completion resume payload has an unsupported child terminal status.")
        };
        // Output holds the completed child's committed values; after a faulted, cancelled or failed child it is {} so a
        // member read gives undefined and no earlier value survives (spec 1245 FR-002).
        var output = payload.Result.Status == WorkflowDispatchStatus.Completed
            ? payload.Output ?? throw new InvalidOperationException("A completed DispatchWorkflow resume payload carries no child output.")
            : EmptyOutput;
        if (payload.WithheldOutputs is { Count: > 0 } withheld)
            context.Warnings?.Report(ChildOutputWithheld(withheld));

        return ValueTask.FromResult(Complete(
            new DispatchWorkflowActivityResult(payload.ChildWorkflowExecutionId, outcome, output, payload.Result),
            outcome));
    }

    private static readonly JsonElement EmptyOutput = JsonDocument.Parse("{}").RootElement.Clone();

    // Names only: the withheld outputs are the child's declared contract names, never their values (ADR 0046 V6).
    private static Elsa.Expressions.Core.Models.ExecutionWarning ChildOutputWithheld(IReadOnlyList<string> names)
    {
        var outputs = string.Join(", ", names.Order(StringComparer.Ordinal));
        return new Elsa.Expressions.Core.Models.ExecutionWarning(
            DispatchWorkflowDiagnostics.ChildOutputWithheldCode,
            $"The child workflow's outputs {outputs} were left out of Output because their value protection policy " +
            "(sensitive, encryption, redaction mode or retention) or their storage does not allow carrying them to the parent.",
            Elsa.Expressions.Core.Models.ExecutionWarningSeverity.Warning,
            new Dictionary<string, string>(StringComparer.Ordinal) { [DispatchWorkflowDiagnostics.WithheldOutputsKey] = outputs });
    }

    private static void ValidatePin(DispatchWorkflowPin pin, string definitionId)
    {
        ArgumentNullException.ThrowIfNull(pin.Executable);
        ArgumentNullException.ThrowIfNull(pin.Source);
        if (!StringComparer.Ordinal.Equals(pin.Source.DefinitionId, definitionId))
            throw new InvalidOperationException("DispatchWorkflow child executable pin does not match the authored workflow definition.");
    }

    private static string DescribeType(object? value) => value switch
    {
        null => "null",
        JsonElement json => $"json:{json.ValueKind}",
        _ => value.GetType().FullName ?? value.GetType().Name
    };
}
