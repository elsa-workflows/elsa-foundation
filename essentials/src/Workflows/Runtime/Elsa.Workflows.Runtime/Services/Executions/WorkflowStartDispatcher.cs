using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using Elsa.Workflows.Runtime.Services.History;
using Elsa.Workflows.Runtime.Services.Triggers;

namespace Elsa.Workflows.Runtime.Services.Executions;

public sealed class WorkflowStartDispatcher : IWorkflowStartDispatcher
{
    // Lazy composition qualifies selected capture/providers at admission; these resolvers do not enable history themselves.
    internal Func<string, (RuntimeHistoryCapturePolicy? Policy, bool? Enabled)>? HistoryAdmission { get; init; }
    internal Func<(IRuntimeHistoryObservationWriter? Writer, IRuntimeHistoryStore? Reader)>? HistoryProvidersResolver { get; init; }

    internal Func<NativeChildHistoryTransport?>? ChildHistoryResolver { get; init; }
    bool IWorkflowStartDispatcher.CanDispatchChildHistorySource(IRuntimeHistoryObservationWriter writer, IRuntimeHistoryStore reader) =>
        ChildHistoryResolver?.Invoke()?.CanRecord(writer, reader, _workflowExecutionStateStore, _timeProvider, _workflowDispatchStore) == true;

    private ValueTask ValidateChildHistoryAsync(WorkflowExecutionStartDispatchRequest request, CancellationToken token) =>
        request.ChildHistorySource is not { } source ? ValueTask.CompletedTask :
        (ChildHistoryResolver?.Invoke() ?? throw new RuntimePostCommitSourceBoundaryException(source.SourceOutboxItemId, source.Intent.Kind,
            new NotSupportedException("The selected start transport cannot preserve native child history responsibility."), true))
            .ValidateAsync(source, request.WorkflowExecutionId ?? throw new InvalidDataException("A native child source requires its deterministic recipient."), null, token);

    bool IWorkflowStartDispatcher.CanPreserveHistoryCausation(string intentKind, IRuntimeHistoryObservationWriter writer, IRuntimeHistoryStore reader)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(intentKind); ArgumentNullException.ThrowIfNull(writer); ArgumentNullException.ThrowIfNull(reader);
        try
        {
            return HistoryAdmission is not null && (_stimulusRequests.Owns(intentKind) || intentKind == WorkflowDispatchLifecycle.StartChildIntentKind) && HistoryProvidersResolver?.Invoke() is { } selected &&
                ReferenceEquals(writer, selected.Writer) && ReferenceEquals(reader, selected.Reader) && writer.CanRecordHistory(reader);
        }
        catch (RuntimePostCommitSourceBoundaryException) { throw; }
        catch (Exception failure)
        { throw new RuntimePostCommitSourceBoundaryException(null, intentKind, failure, RuntimeHistoryReadFailures.IsUnavailable(failure)); }
    }

    bool IWorkflowStartDispatcher.CanDispatchSavedStimulus(IStimulusDeliveryStore sources, IWorkflowExecutableStore material,
        IWorkflowExecutionStateStore executions) => _stimulusRequests.IsConfigured && ReferenceEquals(sources, _stimulusDeliveryStore) &&
        ReferenceEquals(material, _executableStore) && ReferenceEquals(executions, _workflowExecutionStateStore);

    private readonly IWorkflowExecutableStore _executableStore;
    private readonly WorkflowExecutableStartSourceResolver _startSourceResolver;
    private readonly IWorkflowExecutionActorProvider _agentProvider;
    private readonly IRuntimeExecutionIdGenerator _idGenerator;
    private readonly TimeProvider _timeProvider;
    private readonly IWorkflowExecutionPartitionAccessor? _partitionAccessor;
    private readonly IWorkflowExecutableStartPolicy _startPolicy;
    private readonly IWorkflowDispatchStore? _workflowDispatchStore;
    private readonly IWorkflowExecutionStateStore? _workflowExecutionStateStore;
    private readonly IRuntimePersistenceModeResolver? _persistenceModeResolver;
    private readonly IStimulusDeliveryStore? _stimulusDeliveryStore;
    private readonly StimulusDeliveryRequestProjector _stimulusRequests;
    private readonly IWorkflowExecutableInputValidator? _inputValidator;

    public WorkflowStartDispatcher(
        IWorkflowExecutableStore executableStore,
        IWorkflowExecutableSourceReferenceStore sourceReferenceStore,
        IWorkflowExecutionActorProvider agentProvider,
        IRuntimeExecutionIdGenerator idGenerator)
        : this(executableStore, sourceReferenceStore, agentProvider, idGenerator, TimeProvider.System, null, new AllowWorkflowExecutableStartPolicy())
    {
    }

    public WorkflowStartDispatcher(
        IWorkflowExecutableStore executableStore,
        IWorkflowExecutableSourceReferenceStore sourceReferenceStore,
        IWorkflowExecutionActorProvider agentProvider,
        IRuntimeExecutionIdGenerator idGenerator,
        TimeProvider timeProvider)
        : this(executableStore, sourceReferenceStore, agentProvider, idGenerator, timeProvider, null, new AllowWorkflowExecutableStartPolicy())
    {
    }

    public WorkflowStartDispatcher(
        IWorkflowExecutableStore executableStore,
        IWorkflowExecutableSourceReferenceStore sourceReferenceStore,
        IWorkflowExecutionActorProvider agentProvider,
        IRuntimeExecutionIdGenerator idGenerator,
        TimeProvider timeProvider,
        IWorkflowExecutionPartitionAccessor? partitionAccessor)
        : this(executableStore, sourceReferenceStore, agentProvider, idGenerator, timeProvider, partitionAccessor, new AllowWorkflowExecutableStartPolicy())
    {
    }

    public WorkflowStartDispatcher(
        IWorkflowExecutableStore executableStore,
        IWorkflowExecutableSourceReferenceStore sourceReferenceStore,
        IWorkflowExecutionActorProvider agentProvider,
        IRuntimeExecutionIdGenerator idGenerator,
        TimeProvider timeProvider,
        IWorkflowExecutionPartitionAccessor? partitionAccessor,
        IWorkflowExecutableStartPolicy startPolicy)
        : this(
            executableStore,
            sourceReferenceStore,
            agentProvider,
            idGenerator,
            timeProvider,
            partitionAccessor,
            startPolicy,
            null,
            null)
    {
    }

    public WorkflowStartDispatcher(
        IWorkflowExecutableStore executableStore,
        IWorkflowExecutableSourceReferenceStore sourceReferenceStore,
        IWorkflowExecutionActorProvider agentProvider,
        IRuntimeExecutionIdGenerator idGenerator,
        TimeProvider timeProvider,
        IWorkflowExecutionPartitionAccessor? partitionAccessor,
        IWorkflowExecutableStartPolicy startPolicy,
        IWorkflowDispatchStore? workflowDispatchStore,
        IWorkflowExecutionStateStore? workflowExecutionStateStore,
        IRuntimePersistenceModeResolver? persistenceModeResolver = null)
        : this(executableStore, sourceReferenceStore, agentProvider, idGenerator, timeProvider, partitionAccessor,
            startPolicy, workflowDispatchStore, workflowExecutionStateStore, persistenceModeResolver, null) { }

    public WorkflowStartDispatcher(
        IWorkflowExecutableStore executableStore,
        IWorkflowExecutableSourceReferenceStore sourceReferenceStore,
        IWorkflowExecutionActorProvider agentProvider,
        IRuntimeExecutionIdGenerator idGenerator,
        TimeProvider timeProvider,
        IWorkflowExecutionPartitionAccessor? partitionAccessor,
        IWorkflowExecutableStartPolicy startPolicy,
        IWorkflowDispatchStore? workflowDispatchStore,
        IWorkflowExecutionStateStore? workflowExecutionStateStore,
        IRuntimePersistenceModeResolver? persistenceModeResolver,
        IStimulusDeliveryStore? stimulusDeliveryStore)
        : this(executableStore, sourceReferenceStore, agentProvider, idGenerator, timeProvider, partitionAccessor,
            startPolicy, workflowDispatchStore, workflowExecutionStateStore, persistenceModeResolver, stimulusDeliveryStore, []) { }

    public WorkflowStartDispatcher(
        IWorkflowExecutableStore executableStore,
        IWorkflowExecutableSourceReferenceStore sourceReferenceStore,
        IWorkflowExecutionActorProvider agentProvider,
        IRuntimeExecutionIdGenerator idGenerator,
        TimeProvider timeProvider,
        IWorkflowExecutionPartitionAccessor? partitionAccessor,
        IWorkflowExecutableStartPolicy startPolicy,
        IWorkflowDispatchStore? workflowDispatchStore,
        IWorkflowExecutionStateStore? workflowExecutionStateStore,
        IRuntimePersistenceModeResolver? persistenceModeResolver,
        IStimulusDeliveryStore? stimulusDeliveryStore,
        IEnumerable<IStimulusDeliveryIntentAdapter> stimulusIntentAdapters)
        : this(executableStore, sourceReferenceStore, agentProvider, idGenerator, timeProvider, partitionAccessor,
            startPolicy, workflowDispatchStore, workflowExecutionStateStore, persistenceModeResolver, stimulusDeliveryStore,
            stimulusIntentAdapters, null) { }

    public WorkflowStartDispatcher(
        IWorkflowExecutableStore executableStore,
        IWorkflowExecutableSourceReferenceStore sourceReferenceStore,
        IWorkflowExecutionActorProvider agentProvider,
        IRuntimeExecutionIdGenerator idGenerator,
        TimeProvider timeProvider,
        IWorkflowExecutionPartitionAccessor? partitionAccessor,
        IWorkflowExecutableStartPolicy startPolicy,
        IWorkflowDispatchStore? workflowDispatchStore,
        IWorkflowExecutionStateStore? workflowExecutionStateStore,
        IRuntimePersistenceModeResolver? persistenceModeResolver,
        IStimulusDeliveryStore? stimulusDeliveryStore,
        IEnumerable<IStimulusDeliveryIntentAdapter> stimulusIntentAdapters,
        IWorkflowExecutableInputValidator? inputValidator)
    {
        ArgumentNullException.ThrowIfNull(executableStore);
        ArgumentNullException.ThrowIfNull(sourceReferenceStore);
        ArgumentNullException.ThrowIfNull(agentProvider);
        ArgumentNullException.ThrowIfNull(idGenerator);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(startPolicy);

        _executableStore = executableStore;
        _startSourceResolver = new(sourceReferenceStore, timeProvider);
        _agentProvider = agentProvider;
        _idGenerator = idGenerator;
        _timeProvider = timeProvider;
        _partitionAccessor = partitionAccessor;
        _startPolicy = startPolicy;
        _workflowDispatchStore = workflowDispatchStore;
        _workflowExecutionStateStore = workflowExecutionStateStore;
        _persistenceModeResolver = persistenceModeResolver;
        _stimulusDeliveryStore = stimulusDeliveryStore;
        _stimulusRequests = new(stimulusIntentAdapters);
        _inputValidator = inputValidator;
    }

    public async ValueTask<WorkflowExecutionStartDispatchResult> DispatchAsync(
        WorkflowExecutionStartDispatchRequest request,
        WorkflowExecutableReferenceScope requiredScope = WorkflowExecutableReferenceScope.Published,
        WorkflowExecutionCommandDispatchOptions? dispatchOptions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await ValidateChildHistoryAsync(request, cancellationToken);
        if (request.DispatchNestingDepth < 0)
            throw new ArgumentOutOfRangeException(nameof(request), "Dispatch nesting depth cannot be negative.");
        if (request.StartAuthority?.ModelWork is { } modelWorkOrigin)
            ValidateModelWorkInputs(request, modelWorkOrigin);
        var saved = request.StartAuthority?.Kind == WorkflowExecutableStartAuthorityKind.StimulusDelivery
            ? await ReadStimulusStartAsync(request, requiredScope, cancellationToken) : null;

        // A keyed start that already ran is answered before anything else is resolved: the existing execution is the
        // answer even if the workflow has since been unpublished, so a redelivery converges instead of failing (#2195).
        var keyed = KeyedWorkflowStartIdentity.TryGet(request);
        if (keyed is not null && await FindKeyedStartAsync(request, keyed, cancellationToken, saved?.Recipient) is { } duplicate)
        {
            if (saved is not null) _ = await ReadStimulusStartAsync(request, requiredScope, cancellationToken);
            return duplicate;
        }

        var executable = await _executableStore.FindAsync(request.ArtifactId, cancellationToken)
            ?? throw new WorkflowExecutableNotFoundException(request.ArtifactId);

        var resolved = saved is not null
            ? ResolveStimulusExecutable(saved.Recipient, executable)
            : request.StartAuthority?.Kind == WorkflowExecutableStartAuthorityKind.ModelWork
            ? await ResolveModelWorkAsync(request, executable, cancellationToken)
            : request.StartAuthority?.Kind == WorkflowExecutableStartAuthorityKind.RetainedDependency
            ? await ResolveRetainedDependencyAsync(request, executable, cancellationToken)
            : request.StartAuthority?.Kind == WorkflowExecutableStartAuthorityKind.CommittedDispatch
            ? await ResolveCommittedDispatchAsync(request, executable, cancellationToken)
            : await ResolvePinnedExecutableAsync(request, executable, requiredScope, cancellationToken);
        var partition = request.Partition ?? CurrentPartition();
        if (resolved.Dispatch is not null && _workflowExecutionStateStore is not null)
        {
            var workflowExecutionId = request.WorkflowExecutionId!;
            var existing = await _workflowExecutionStateStore.FindAsync(workflowExecutionId, cancellationToken);
            if (existing is not null)
            {
                return ExistingDispatchResult(
                    existing,
                    resolved.Dispatch,
                    resolved.Identity,
                    resolved.Source,
                    request.DispatchNestingDepth);
            }
        }

        var validatedInputs = ApplyInputContract(executable, request.Inputs);
        await EnforceStartPolicyAsync(request, resolved.Identity, partition, cancellationToken);
        if (saved is not null) _ = await ReadStimulusStartAsync(request, requiredScope, cancellationToken);
        return await DispatchCoreAsync(
            request,
            validatedInputs.NormalizedInputs,
            resolved.Identity,
            resolved.Source,
            resolved.Dispatch,
            keyed,
            partition,
            requiredScope,
            _persistenceModeResolver?.Resolve(executable),
            saved?.Origin,
            dispatchOptions,
            cancellationToken,
            validatedInputs.Warnings,
            saved?.HistoryCausation ?? request.ChildHistorySource?.Intent.HistoryCausation);
    }

    private async ValueTask<WorkflowExecutionStartDispatchResult?> FindKeyedStartAsync(
        WorkflowExecutionStartDispatchRequest request,
        KeyedWorkflowStartIdentity keyed,
        CancellationToken cancellationToken,
        StimulusStartRecipient? saved)
    {
        // Without durable execution state a duplicate cannot be recognized, and re-running a start into an execution id
        // that already exists is worse than the double start keying prevents. Refuse it loudly.
        if (_workflowExecutionStateStore is null)
        {
            throw new InvalidOperationException(
                $"Keyed workflow start '{keyed.StartKey}' requires an {nameof(IWorkflowExecutionStateStore)} to recognize a duplicate delivery.");
        }

        var existing = await _workflowExecutionStateStore.FindAsync(keyed.WorkflowExecutionId, cancellationToken);
        if (existing is null)
            return null;
        if (request.StartAuthority?.ModelWork is { } modelWork &&
            (!modelWork.IsEquivalentTo(existing.ModelWorkOrigin) || existing.TenantId != request.TenantId ||
             existing.Partition != request.Partition || existing.Authority is null || request.Authority is null ||
             !WorkflowExecutionAuthoritySnapshot.Matches(existing.Authority, request.Authority.SystemIdentity,
                 request.Authority.RootInitiator, request.Authority.Metadata)))
            throw AuthorityRejected("model-work-duplicate-mismatch", "The existing native worker differs from its exact model invocation.");
        if (request.StartAuthority?.Kind == WorkflowExecutableStartAuthorityKind.StimulusDelivery &&
            (saved is null || !WorkflowExecutableIdentityComparer.MatchesPinnedSnapshot(existing.PinnedExecutable, saved.Executable)))
            throw AuthorityRejected("stimulus-delivery-duplicate-pin-mismatch", "The existing keyed start differs from the complete saved executable pin.");
        if (request.StartAuthority?.Kind == WorkflowExecutableStartAuthorityKind.StimulusDelivery &&
            (existing.TenantId != request.TenantId || existing.Partition != (request.Partition ?? CurrentPartition()) ||
             existing.RunKind != request.RunKind || !WorkflowTestScope.ContextEquals(existing.TestScope, request.TestScope) ||
             existing.ParentWorkflowExecutionId is not null || existing.DispatchNestingDepth != 0 || existing.CorrelationId is not null ||
             !AuthorityEquals(existing.Authority, request.Authority)))
            throw AuthorityRejected("stimulus-delivery-duplicate-scope-mismatch", "The existing keyed start belongs to a different execution scope.");
        // An occurrence start (#2198) names its occurrence whichever publication of the trigger fires it, so an execution a
        // replaced publication's artifact started for it is the duplicate, not a conflict.
        if (keyed.IsArtifactScoped && !StringComparer.Ordinal.Equals(existing.PinnedExecutable.ArtifactId, request.ArtifactId))
        {
            throw new InvalidOperationException(
                $"Workflow execution '{existing.WorkflowExecutionId}' already exists for artifact '{existing.PinnedExecutable.ArtifactId}', not for keyed start '{keyed.StartKey}' of artifact '{request.ArtifactId}'.");
        }

        return DuplicateStartResult(existing, keyed.EnvelopeId, existing.PinnedExecutable, existing.PinnedSource);
    }

    private async ValueTask<SavedStimulusStart> ReadStimulusStartAsync(WorkflowExecutionStartDispatchRequest request,
        WorkflowExecutableReferenceScope requiredScope, CancellationToken cancellationToken)
    {
        if (_stimulusDeliveryStore is null)
            throw AuthorityRejected("stimulus-delivery-source-unavailable", "Saved stimulus authority requires verified provider admission.");
        var authority = request.StartAuthority!.StimulusDelivery!;
        var source = await _stimulusDeliveryStore.ReadSavedStartSourceAsync(authority, cancellationToken);
        var snapshot = source.Claim.Item.RecipientSnapshot;
        if (snapshot is null || snapshot.RetentionAcceptanceVersion != StimulusDeliverySnapshot.CurrentRetentionAcceptanceVersion ||
            !snapshot.MatchesSource(source) || source.SourceOutboxItemId != authority.SourceOutboxItemId ||
            source.IntentFingerprint != authority.IntentFingerprint || source.Scope != authority.Scope ||
            source.Claim.OwnerId != authority.OwnerId || source.Claim.FencingToken != authority.FencingToken)
            throw AuthorityRejected("stimulus-delivery-cohort-unverified", "No verified exact cohort authorizes the saved start.");
        if (!_stimulusRequests.Owns(source.Intent.Kind))
            throw AuthorityRejected("stimulus-delivery-source-input-unavailable", "Saved start admission requires the canonical intent's owning decoder.");
        var canonical = _stimulusRequests.Read(source);
        var publisher = _workflowExecutionStateStore is null ? null :
            await _workflowExecutionStateStore.FindAsync(source.Intent.WorkflowExecutionId, cancellationToken);
        if (publisher is null)
            throw AuthorityRejected("stimulus-delivery-publisher-unavailable", "The actual saved source publisher is unavailable.");
        StimulusDeliveryServices.ValidateWinner(source, canonical, publisher);
        if (request.RequestedBy != canonical.RequestedBy || !SameStimulusInput(request.StimulusInput, canonical.Input))
            throw AuthorityRejected("stimulus-delivery-input-mismatch", "The saved start differs from its canonical persisted stimulus input or source identity.");
        var recipient = snapshot.Starts.SingleOrDefault(entry => entry.Binding.TriggerBindingId == authority.TriggerBindingId);
        if (recipient is null || !recipient.SourceProvenanceCaptured)
            throw AuthorityRejected("stimulus-delivery-binding-not-found", "The exact captured start binding is unavailable.");
        var key = source.Intent.IdempotencyKey is { } originalKey
            ? KeyedWorkflowStartIdentity.For(originalKey, recipient.Executable.ArtifactId) : null;
        if (key is null || request.WorkflowExecutionId != key.WorkflowExecutionId || request.IdempotencyKey != key.StartKey ||
            request.ArtifactId != recipient.Executable.ArtifactId || request.TriggerNodeId != recipient.Binding.ExecutableNodeId ||
            !WorkflowExecutionAuthoritySnapshot.MetadataEquals(request.TriggerMetadata, recipient.Binding.Metadata))
            throw AuthorityRejected("stimulus-delivery-entry-mismatch", "The request differs from the exact saved binding or original start identity.");
        // Ordinary stimulus starts are published roots. A saved publication choice grants no child/test scope,
        // variables, inputs or authority override; current ordinary start policy still evaluates the root caller.
        if (requiredScope != WorkflowExecutableReferenceScope.Published || request.RunKind != WorkflowRunKind.PublishedRun ||
            request.ParentWorkflowExecutionId is not null || request.CorrelationId is not null || request.DispatchNestingDepth != 0 ||
            request.TestScope is not null || request.TenantId != snapshot.Scope.TenantId || request.Partition != snapshot.Scope.Partition ||
            request.Variables.Count != 0 || request.Inputs.Count != 0 ||
            !WorkflowExecutionAuthoritySnapshot.Matches(request.Authority, request.RequestedBy, request.RequestedBy))
            throw AuthorityRejected("stimulus-delivery-context-mismatch", "The saved start cannot override its ordinary root scope or authority.");
        var origin = NativeIngressCheckpointAuthority.HasBoundScope(publisher, source.Scope.Value)
            ? new RuntimeStimulusDeliveryOrigin(1, source.Scope, source.SourceOutboxItemId, source.IntentFingerprint, authority.TriggerBindingId) : null;
        return new(recipient, origin, source.Intent.HistoryCausation);
    }

    private sealed record SavedStimulusStart(StimulusStartRecipient Recipient, RuntimeStimulusDeliveryOrigin? Origin, RuntimeHistoryCausation? HistoryCausation);

    private static bool SameStimulusInput(JsonElement? supplied, JsonElement? canonical) =>
        supplied.HasValue == canonical.HasValue && (!supplied.HasValue ||
            supplied.Value.ValueKind != JsonValueKind.Undefined && canonical!.Value.ValueKind != JsonValueKind.Undefined &&
            Elsa.Serialization.Core.JsonCanonicalForm.Equals(supplied.Value, canonical.Value));

    private static ResolvedPinnedExecutable ResolveStimulusExecutable(StimulusStartRecipient saved, WorkflowExecutable executable)
    {
        if (!WorkflowExecutableIdentityComparer.MatchesPinnedSnapshot(executable.Identity, saved.Executable))
            throw AuthorityRejected("stimulus-delivery-pin-mismatch", "The retained executable differs from the complete saved pin.");
        return new(saved.Executable, saved.SourceProvenance, null);
    }

    private async ValueTask<ResolvedPinnedExecutable> ResolveModelWorkAsync(WorkflowExecutionStartDispatchRequest request,
        WorkflowExecutable child, CancellationToken cancellationToken)
    {
        var origin = request.StartAuthority!.ModelWork!;
        ValidateModelWorkInputs(request, origin);
        if (request.ParentWorkflowExecutionId is not null || request.Authority is null || request.SourceSelection is not null ||
            request.WorkflowExecutionId != origin.WorkerExecutionId || request.Partition?.Value != origin.Scope.Value ||
            request.RunKind != WorkflowRunKind.PublishedRun || !WorkflowExecutableIdentityComparer.MatchesPinnedSnapshot(child.Identity, origin.WorkerExecutable))
            throw AuthorityRejected("model-work-context-mismatch", "Native work requires its exact model-owned root worker context.");
        var parent = await _executableStore.FindMaterialAsync(origin.Executable.ArtifactId, cancellationToken);
        if (parent?.Model is not { } model || parent.IncarnationId != origin.MaterialIncarnationId || model.Protocol != origin.Protocol ||
            !WorkflowExecutableIdentityComparer.MatchesPinnedSnapshot(parent.Identity, origin.Executable) ||
            !model.Dependencies.Any(dependency => dependency.BindingId == origin.BindingId &&
                WorkflowExecutableIdentityComparer.MatchesPinnedSnapshot(dependency.Executable, origin.WorkerExecutable)))
            throw AuthorityRejected("model-work-dependency-mismatch", "The model does not retain this exact native worker dependency.");
        // Current work eligibility and committed source authority are checked again by the model's checkpoint
        // enricher; its physical model compare is atomic with the worker's initial state and root-work outbox.
        return new(child.Identity, null, null);
    }

    private static void ValidateModelWorkInputs(WorkflowExecutionStartDispatchRequest request, RuntimeModelNativeWorkOrigin origin)
    {
        var supplied = WorkflowExecutionStartCommandPayload.ToJsonValues(request.Inputs);
        var matches = origin.FormatVersion == 1 ? supplied.Count == 0 :
            origin.Inputs is { } captured && supplied.Count == captured.Count &&
            captured.All(item => supplied.TryGetValue(item.Key, out var value) && Elsa.Serialization.Core.JsonCanonicalForm.Equals(item.Value, value));
        if (!matches)
            throw AuthorityRejected("model-work-input-mismatch", "Native model work must preserve its exact committed declared inputs.");
    }

    private async ValueTask<ResolvedPinnedExecutable> ResolveRetainedDependencyAsync(
        WorkflowExecutionStartDispatchRequest request,
        WorkflowExecutable child,
        CancellationToken cancellationToken)
    {
        var authority = request.StartAuthority!.RetainedDependency!;
        var parent = await _executableStore.FindAsync(authority.ParentArtifactId, cancellationToken);
        if (parent is null)
        {
            throw AuthorityRejected(
                "retained-dependency-parent-not-found",
                "The retained parent executable is unavailable.");
        }

        if (!StringComparer.Ordinal.Equals(parent.Identity.ArtifactHash, authority.ParentArtifactHash))
        {
            throw AuthorityRejected(
                "retained-dependency-parent-hash-mismatch",
                "The retained parent executable does not match the authorized immutable identity.");
        }

        var exactEdge = parent.Dependencies.Any(dependency =>
            StringComparer.Ordinal.Equals(dependency.ArtifactId, child.Identity.ArtifactId) &&
            StringComparer.Ordinal.Equals(dependency.ArtifactHash, child.Identity.ArtifactHash) &&
            dependency.DispatchNodeIds.Contains(authority.DispatchNodeId, StringComparer.Ordinal));
        if (!exactEdge)
        {
            throw AuthorityRejected(
                "retained-dependency-edge-mismatch",
                "The retained parent does not authorize this exact child executable and dispatch node.");
        }

        if (_workflowDispatchStore is null)
            return new(child.Identity, null, null);
        if (request.ParentWorkflowExecutionId is null || request.WorkflowExecutionId is null || request.Partition is null)
        {
            throw AuthorityRejected(
                "retained-dependency-dispatch-context-missing",
                "The retained dependency start is missing committed dispatch context.");
        }

        var committedDispatches = await _workflowDispatchStore.ListAsync(request.ParentWorkflowExecutionId, cancellationToken);
        var identityCandidates = committedDispatches.Where(dispatch =>
            StringComparer.Ordinal.Equals(dispatch.ChildWorkflowExecutionId, request.WorkflowExecutionId) &&
            WorkflowExecutableIdentityComparer.MatchesPinnedSnapshot(dispatch.ChildExecutable, child.Identity))
            .ToArray();
        var committedDispatch = identityCandidates.SingleOrDefault(dispatch =>
            StringComparer.Ordinal.Equals(dispatch.CorrelationId, request.CorrelationId) &&
            StringComparer.Ordinal.Equals(dispatch.TenantId, request.TenantId) &&
            Equals(dispatch.Partition, request.Partition) &&
            dispatch.RunKind == request.RunKind &&
            dispatch.DispatchNestingDepth == request.DispatchNestingDepth &&
            WorkflowTestScope.ContextEquals(dispatch.TestScope, request.TestScope) &&
            AuthorityEquals(request.Authority, dispatch.Authority));
        if (committedDispatch is null)
        {
            var mismatch = identityCandidates.Length == 1
                ? $" Context mismatches: {DescribeDispatchContextMismatch(identityCandidates[0], request)}."
                : $" Matching identity candidates: {identityCandidates.Length}.";
            throw AuthorityRejected(
                "retained-dependency-dispatch-not-found",
                "No committed dispatch authorizes this retained dependency start." + mismatch);
        }

        // Retained-dependency authority is the immutable provenance for this start. Historical source
        // provenance remains on the dispatch record for inspection, but must not be copied into the start
        // command because the canonical payload deliberately makes those authority modes mutually exclusive.
        return new(child.Identity, null, committedDispatch);
    }

    // Spec 1255 FR-007 (ADR 0043 run-time dispatch amendment): a step that resolved its target when it ran committed a
    // dispatch record naming the exact child executable and the publication it chose. That record, while it has not
    // ended, authorizes this one start, also after the publication was replaced or retired. Nothing is selected here.
    private async ValueTask<ResolvedPinnedExecutable> ResolveCommittedDispatchAsync(
        WorkflowExecutionStartDispatchRequest request,
        WorkflowExecutable child,
        CancellationToken cancellationToken)
    {
        if (_workflowDispatchStore is null)
        {
            throw AuthorityRejected(
                "committed-dispatch-store-unavailable",
                "Committed-dispatch authority requires the workflow dispatch store.");
        }

        if (request.ParentWorkflowExecutionId is null || request.WorkflowExecutionId is null || request.Partition is null)
        {
            throw AuthorityRejected(
                "committed-dispatch-context-missing",
                "The committed-dispatch start is missing committed dispatch context.");
        }

        var committedDispatches = await _workflowDispatchStore.ListAsync(request.ParentWorkflowExecutionId, cancellationToken);
        var committedDispatch = committedDispatches.SingleOrDefault(dispatch =>
            StringComparer.Ordinal.Equals(dispatch.ChildWorkflowExecutionId, request.WorkflowExecutionId) &&
            WorkflowExecutableIdentityComparer.MatchesPinnedSnapshot(dispatch.ChildExecutable, child.Identity) &&
            StringComparer.Ordinal.Equals(dispatch.CorrelationId, request.CorrelationId) &&
            StringComparer.Ordinal.Equals(dispatch.TenantId, request.TenantId) &&
            Equals(dispatch.Partition, request.Partition) &&
            dispatch.RunKind == request.RunKind &&
            dispatch.DispatchNestingDepth == request.DispatchNestingDepth &&
            WorkflowTestScope.ContextEquals(dispatch.TestScope, request.TestScope) &&
            AuthorityEquals(request.Authority, dispatch.Authority));
        if (committedDispatch is null)
        {
            throw AuthorityRejected(
                "committed-dispatch-not-found",
                "No committed dispatch authorizes this start.");
        }

        if (!committedDispatch.Metadata.TryGetValue(RuntimeMetadataKeys.DispatchTargetResolvedAtRunTime, out var resolvedAtRunTime) ||
            !StringComparer.Ordinal.Equals(resolvedAtRunTime, "true"))
        {
            throw AuthorityRejected(
                "committed-dispatch-target-not-resolved-at-run-time",
                "The committed dispatch pinned its target at publication; its start needs the parent's dependency edge or a live publication.");
        }

        // A record that has ended authorizes no new child. A redelivery that arrives after the child ran is not a new
        // child: the caller answers it from the child's own state, as it does for every dispatch start.
        if (committedDispatch.Status is not (WorkflowDispatchStatus.Pending or WorkflowDispatchStatus.Started) &&
            (_workflowExecutionStateStore is null ||
             await _workflowExecutionStateStore.FindAsync(request.WorkflowExecutionId, cancellationToken) is null))
        {
            throw AuthorityRejected(
                "committed-dispatch-ended",
                "The committed dispatch has ended and no longer authorizes a start.");
        }

        return new(child.Identity, committedDispatch.ChildSource, committedDispatch);
    }

    private static string DescribeDispatchContextMismatch(
        WorkflowDispatchRecord dispatch,
        WorkflowExecutionStartDispatchRequest request)
    {
        var mismatches = new List<string>();
        if (!StringComparer.Ordinal.Equals(dispatch.CorrelationId, request.CorrelationId)) mismatches.Add(nameof(request.CorrelationId));
        if (!StringComparer.Ordinal.Equals(dispatch.TenantId, request.TenantId)) mismatches.Add(nameof(request.TenantId));
        if (!Equals(dispatch.Partition, request.Partition)) mismatches.Add(nameof(request.Partition));
        if (dispatch.RunKind != request.RunKind) mismatches.Add(nameof(request.RunKind));
        if (dispatch.DispatchNestingDepth != request.DispatchNestingDepth) mismatches.Add(nameof(request.DispatchNestingDepth));
        if (!WorkflowTestScope.ContextEquals(dispatch.TestScope, request.TestScope)) mismatches.Add(nameof(request.TestScope));
        if (!AuthorityEquals(request.Authority, dispatch.Authority)) mismatches.Add(nameof(request.Authority));
        return mismatches.Count == 0 ? "none (multiple candidates)" : string.Join(", ", mismatches);
    }

    private async ValueTask EnforceStartPolicyAsync(
        WorkflowExecutionStartDispatchRequest request,
        WorkflowExecutableIdentity executable,
        WorkflowExecutionPartition partition,
        CancellationToken cancellationToken)
    {
        var context = new WorkflowExecutableStartPolicyContext(
            executable,
            request.StartAuthority?.Kind ?? WorkflowExecutableStartAuthorityKind.LiveReference,
            request.RequestedBy,
            request.Authority,
            request.RunKind,
            request.TenantId,
            partition,
            request.DispatchNestingDepth);
        var decision = await _startPolicy.EvaluateAsync(context, cancellationToken)
            ?? throw new InvalidOperationException($"{nameof(IWorkflowExecutableStartPolicy)} returned no decision.");
        if (!decision.IsAllowed)
        {
            throw new WorkflowExecutableStartRejectedException(
                WorkflowExecutableStartRejectionCategory.Policy,
                decision.ReasonCode!,
                decision.Message!);
        }
    }

    private static WorkflowExecutableStartRejectedException AuthorityRejected(string reasonCode, string message) =>
        new(WorkflowExecutableStartRejectionCategory.Authority, reasonCode, message);

    private async ValueTask<ResolvedPinnedExecutable> ResolvePinnedExecutableAsync(
        WorkflowExecutionStartDispatchRequest request, WorkflowExecutable executable,
        WorkflowExecutableReferenceScope requiredScope, CancellationToken cancellationToken) =>
        new(executable.Identity, await _startSourceResolver.ResolveAsync(request.ArtifactId, request.SourceSelection,
            request.ProvenanceRequirement, requiredScope, cancellationToken), null);

    // Every start applies its executable's input contract before the command is enqueued (#3728): declared defaults fill
    // omitted inputs, and a blank, unknown, duplicate or mistyped input or a missing required one refuses the start. A
    // legacy artifact without a contract, or a dispatcher composed without a validator, keeps the supplied inputs.
    private WorkflowExecutableInputValidation ApplyInputContract(WorkflowExecutable executable, IReadOnlyDictionary<string, object?> inputs)
    {
        var supplied = WorkflowExecutionStartCommandPayload.ToJsonValues(inputs);
        if (executable.InputContract is not { } contract || _inputValidator is null)
            return WorkflowExecutableInputValidation.Success(supplied);

        var validation = _inputValidator.Validate(contract, supplied, executable.ValuePolicies);
        if (!validation.IsValid)
        {
            throw new WorkflowExecutableStartRejectedException(
                WorkflowExecutableStartRejectionCategory.Input,
                validation.Findings.First().ReasonCode,
                string.Join(" ", validation.Findings.Select(finding => finding.Message))) { InputPath = validation.Findings.First().JsonPath };
        }

        return validation;
    }

    private async ValueTask<WorkflowExecutionStartDispatchResult> DispatchCoreAsync(
        WorkflowExecutionStartDispatchRequest request,
        IReadOnlyDictionary<string, JsonElement> inputs,
        WorkflowExecutableIdentity pinnedIdentity,
        WorkflowExecutableSourceProvenance? pinnedSource,
        WorkflowDispatchRecord? retainedDispatch,
        KeyedWorkflowStartIdentity? keyed,
        WorkflowExecutionPartition partition,
        WorkflowExecutableReferenceScope requiredScope,
        PersistenceMode? persistenceMode,
        RuntimeStimulusDeliveryOrigin? savedOrigin,
        WorkflowExecutionCommandDispatchOptions? dispatchOptions,
        CancellationToken cancellationToken,
        IReadOnlyList<Elsa.Expressions.Core.Models.ExecutionWarning> inputWarnings,
        RuntimeHistoryCausation? historyCausation = null)
    {
        var workflowExecutionId = request.WorkflowExecutionId ?? _idGenerator.NewWorkflowExecutionId();
        var requestedAt = _timeProvider.GetUtcNow();
        var enqueuedAt = retainedDispatch?.CreatedAt ?? requestedAt;
        var metadata = CreateDispatchMetadata(request, pinnedIdentity, pinnedSource, retainedDispatch, requiredScope, persistenceMode);
        var history = HistoryAdmission?.Invoke(workflowExecutionId) ?? (null, null);
        if (savedOrigin is not null)
        {
            var protectedMetadata = metadata.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            protectedMetadata[SavedStimulusStartSeal.OriginMetadata] = JsonSerializer.Serialize(savedOrigin, options: Elsa.Serialization.Core.JsonBaseline.Options);
            metadata = protectedMetadata;
        }
        var payload = JsonSerializer.SerializeToElement(new WorkflowExecutionStartCommandPayload(
            pinnedExecutable: pinnedIdentity,
            requestedArtifactId: request.ArtifactId,
            variables: WorkflowExecutionStartCommandPayload.ToJsonValues(request.Variables),
            inputs: inputs,
            stimulusInput: request.StimulusInput,
            triggerNodeId: request.TriggerNodeId,
            runKind: request.RunKind,
            pinnedSource: pinnedSource,
            parentWorkflowExecutionId: request.ParentWorkflowExecutionId,
            correlationId: request.CorrelationId,
            tenantId: request.TenantId,
            partition: partition,
            authority: request.Authority,
            startAuthority: request.StartAuthority,
            dispatchNestingDepth: request.DispatchNestingDepth,
            testScope: request.TestScope,
            triggerMetadata: request.TriggerMetadata)
        {
            InputWarnings = inputWarnings.Count == 0 ? null : inputWarnings,
            HistoryCausation = historyCausation,
            HistoryCapturePolicy = history.Item1,
            HistoryCaptureEnabledAtAdmission = history.Item2,
            StimulusDeliveryOrigin = savedOrigin
        }, Elsa.Serialization.Core.JsonBaseline.Options);
        if (request.StartAuthority?.Kind == WorkflowExecutableStartAuthorityKind.StimulusDelivery)
            ValidateSavedCommandRoundTrip(request, pinnedIdentity, pinnedSource, partition, payload, savedOrigin, historyCausation);

        // A retained dispatch and a keyed start both name their command and envelope deterministically, so a repeated
        // delivery enqueues the same start work item and the queue keeps the first.
        var command = new WorkflowExecutionCommand(
            CommandId: retainedDispatch is not null
                ? $"{retainedDispatch.DispatchId}:command:start"
                : keyed?.CommandId ?? _idGenerator.NewWorkflowExecutionCommandId(),
            WorkflowExecutionId: workflowExecutionId,
            Kind: WorkflowExecutionCommandKind.Start,
            EnqueuedAt: enqueuedAt,
            Payload: payload.Clone(),
            Metadata: metadata);

        var envelope = new WorkflowExecutionCommandEnvelope(
            envelopeId: retainedDispatch is not null
                ? $"{retainedDispatch.DispatchId}:envelope:start"
                : keyed?.EnvelopeId ?? _idGenerator.NewWorkflowExecutionCommandEnvelopeId(),
            workflowExecutionId: workflowExecutionId,
            command: command,
            idempotencyKey: request.IdempotencyKey ?? CreateDefaultIdempotencyKey(workflowExecutionId, pinnedIdentity.ArtifactId),
            deliveryMode: WorkflowExecutionCommandDeliveryMode.AtLeastOnce,
            enqueuedAt: enqueuedAt,
            metadata: metadata,
            partition: partition);

        if (savedOrigin is not null)
            envelope = await _stimulusDeliveryStore!.SealSavedStartAsync(request.StartAuthority!.StimulusDelivery!, envelope, cancellationToken);

        var activationRequest = new WorkflowExecutionActorActivationRequest(
            workflowExecutionId: workflowExecutionId,
            reason: WorkflowExecutionActorActivationReason.Start,
            requestedAt: requestedAt,
            requestedBy: request.RequestedBy,
            requiredCapabilities: WorkflowExecutionActorCapabilities.None,
            metadata: metadata,
            partition: partition);

        var agent = await _agentProvider.GetAgentAsync(activationRequest, cancellationToken);
        if (request.StartAuthority?.Kind == WorkflowExecutableStartAuthorityKind.StimulusDelivery)
            _ = await ReadStimulusStartAsync(request, requiredScope, cancellationToken);
        await ValidateChildHistoryAsync(request, cancellationToken);
        var dispatchResult = await agent.EnqueueAsync(envelope, dispatchOptions ?? WorkflowExecutionCommandDispatchOptions.Default, cancellationToken);

        return new WorkflowExecutionStartDispatchResult(
            workflowExecutionId: workflowExecutionId,
            pinnedExecutable: pinnedIdentity,
            commandDispatch: dispatchResult,
            agent: agent.Descriptor,
            pinnedSource: pinnedSource);
    }

    private static void ValidateSavedCommandRoundTrip(WorkflowExecutionStartDispatchRequest request,
        WorkflowExecutableIdentity identity, WorkflowExecutableSourceProvenance? source, WorkflowExecutionPartition partition, JsonElement payload, RuntimeStimulusDeliveryOrigin? savedOrigin, RuntimeHistoryCausation? historyCausation)
    {
        // Commands use the shared baseline. Invalid UTF-16 in an internal capture must not silently
        // become a different binding/provenance when System.Text.Json replaces an unpaired surrogate.
        var restored = payload.Deserialize<WorkflowExecutionStartCommandPayload>(Elsa.Serialization.Core.JsonBaseline.Options)!;
        var expected = request.StartAuthority!.StimulusDelivery!;
        var actual = restored.StartAuthority?.StimulusDelivery;
        if (restored.HistoryCausation != historyCausation || !WorkflowExecutableIdentityComparer.MatchesPinnedSnapshot(restored.PinnedExecutable, identity) ||
            restored.PinnedSource != source || restored.TriggerNodeId != request.TriggerNodeId ||
            !WorkflowExecutionAuthoritySnapshot.MetadataEquals(restored.TriggerMetadata, request.TriggerMetadata) ||
            restored.TenantId != request.TenantId || restored.Partition != partition ||
            !AuthorityEquals(restored.Authority, request.Authority) || actual is null ||
            actual.SourceOutboxItemId != expected.SourceOutboxItemId || actual.IntentFingerprint != expected.IntentFingerprint ||
            actual.Scope != expected.Scope || actual.OwnerId != expected.OwnerId || actual.FencingToken != expected.FencingToken ||
            actual.TriggerBindingId != expected.TriggerBindingId ||
            (savedOrigin is null ? restored.StimulusDeliveryOrigin is not null : !savedOrigin.IsEquivalentTo(restored.StimulusDeliveryOrigin)))
            throw AuthorityRejected("stimulus-delivery-command-unrepresentable", "The ordinary start command cannot preserve the exact saved binding and provenance.");
    }

    private static IReadOnlyDictionary<string, string> CreateDispatchMetadata(
        WorkflowExecutionStartDispatchRequest request,
        WorkflowExecutableIdentity identity,
        WorkflowExecutableSourceProvenance? source,
        WorkflowDispatchRecord? retainedDispatch,
        WorkflowExecutableReferenceScope requiredScope,
        PersistenceMode? persistenceMode)
    {
        var metadata = request.Metadata.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
        // The run's persistence mode, decided here once: the workflow's choice over the host default. The scheduler queue
        // keeps it on the start until the run's first commit, so a drain that runs a never-committed run again finds the
        // same mode. A caller cannot supply it.
        metadata.Remove(RuntimeMetadataKeys.PersistenceMode);
        metadata.Remove(SavedStimulusStartSeal.OriginMetadata);
        if (persistenceMode is { } mode)
            metadata[RuntimeMetadataKeys.PersistenceMode] = mode.ToString();
        // Diagnostic breadcrumb only — never read back or matched, so it is safe for this value to track the type name.
        metadata["runtime.dispatcher"] = nameof(WorkflowStartDispatcher);
        metadata["runtime.artifactId"] = identity.ArtifactId;
        metadata["runtime.artifactVersion"] = source?.ArtifactVersion ?? identity.ArtifactVersion;
        metadata["runtime.artifactHash"] = identity.ArtifactHash;
        metadata[RuntimeMetadataKeys.WorkflowExecutionOrigin] = requiredScope.ToString();
        if (source?.SourceReferenceId is { } sourceReferenceId)
            metadata[RuntimeMetadataKeys.SourceReferenceId] = sourceReferenceId;
        if (retainedDispatch is not null)
            metadata[RuntimeMetadataKeys.WorkflowDispatchId] = retainedDispatch.DispatchId;
        return RuntimeModelMetadata.Snapshot(metadata);
    }

    private static string CreateDefaultIdempotencyKey(string workflowExecutionId, string artifactId) =>
        $"{workflowExecutionId}:start:{artifactId}";

    private WorkflowExecutionPartition CurrentPartition()
    {
        if (_partitionAccessor is null)
            return new WorkflowExecutionPartition(WorkflowExecutionPartition.DefaultValue);

        return _partitionAccessor.Current;
    }

    private sealed record ResolvedPinnedExecutable(
        WorkflowExecutableIdentity Identity,
        WorkflowExecutableSourceProvenance? Source,
        WorkflowDispatchRecord? Dispatch);

    private static WorkflowExecutionStartDispatchResult ExistingDispatchResult(
        WorkflowExecutionState existing,
        WorkflowDispatchRecord dispatch,
        WorkflowExecutableIdentity pinnedIdentity,
        WorkflowExecutableSourceProvenance? pinnedSource,
        int dispatchNestingDepth)
    {
        var exact = WorkflowExecutableIdentityComparer.MatchesPinnedSnapshot(existing.PinnedExecutable, pinnedIdentity) &&
            Equals(existing.PinnedSource, pinnedSource) &&
            StringComparer.Ordinal.Equals(existing.ParentWorkflowExecutionId, dispatch.ParentWorkflowExecutionId) &&
            StringComparer.Ordinal.Equals(existing.CorrelationId, dispatch.CorrelationId) &&
            StringComparer.Ordinal.Equals(existing.TenantId, dispatch.TenantId) &&
            Equals(existing.Partition, dispatch.Partition) &&
            existing.RunKind == dispatch.RunKind &&
            existing.DispatchNestingDepth == dispatchNestingDepth &&
            WorkflowTestScope.ContextEquals(existing.TestScope, dispatch.TestScope) &&
            AuthorityEquals(existing.Authority, dispatch.Authority);
        if (!exact)
            throw new InvalidOperationException($"Workflow execution '{existing.WorkflowExecutionId}' already exists with conflicting dispatch identity or context.");

        return DuplicateStartResult(existing, $"{dispatch.DispatchId}:envelope:start", pinnedIdentity, pinnedSource);
    }

    private static WorkflowExecutionStartDispatchResult DuplicateStartResult(
        WorkflowExecutionState existing,
        string envelopeId,
        WorkflowExecutableIdentity pinnedIdentity,
        WorkflowExecutableSourceProvenance? pinnedSource) =>
        new(
            existing.WorkflowExecutionId,
            pinnedIdentity,
            new WorkflowExecutionCommandDispatchResult(
                envelopeId,
                existing.WorkflowExecutionId,
                WorkflowExecutionCommandDispatchStatus.Duplicate,
                existing.UpdatedAt ?? existing.StartedAt ?? existing.CreatedAt),
            new WorkflowExecutionActorDescriptor(
                existing.WorkflowExecutionId,
                $"existing:{existing.WorkflowExecutionId}",
                "durable-state",
                WorkflowExecutionActorStatus.Passivated,
                WorkflowExecutionActorCapabilities.None,
                existing.StartedAt ?? existing.CreatedAt),
            pinnedSource);

    private static bool AuthorityEquals(
        WorkflowExecutionAuthoritySnapshot? existing,
        WorkflowExecutionAuthoritySnapshot expected) =>
        existing is not null &&
        StringComparer.Ordinal.Equals(existing.SystemIdentity, expected.SystemIdentity) &&
        StringComparer.Ordinal.Equals(existing.RootInitiator, expected.RootInitiator) &&
        existing.Metadata.Count == expected.Metadata.Count &&
        existing.Metadata.All(item => expected.Metadata.TryGetValue(item.Key, out var value) && StringComparer.Ordinal.Equals(item.Value, value));
}
