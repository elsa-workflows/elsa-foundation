using System.Globalization;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Services;
using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Engine.Serving.ActivationStrategies;
using Elsa.Workflows.Runtime.Services.Executions;
using Elsa.Workflows.Engine.Contracts;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Microsoft.Extensions.DependencyInjection;
using Admission = Elsa.Workflows.Engine.Contracts.Admission;

namespace Elsa.Workflows.Engine.Hosting;

internal delegate ValueTask<Admission> StartPublishedEngineRun(string operationId, StartSpec start, CancellationToken token);
internal delegate ValueTask<InlineStartOutcome> StartPublishedInlineRun(string operationId, StartSpec start, Workflow executable,
    CancellationToken token);

/// <summary>Admits ordinary published Execute requests through the installed workflow engine.</summary>
internal sealed class EnginePublishedRunDispatcher(IServiceScopeFactory scopes, EngineServing serving, PersistenceScope persistence,
    StartPublishedEngineRun start, StartPublishedInlineRun? inline = null, bool fencesPublicationAtAdmission = false,
    StartPublishedInlineRun? durableInline = null, Func<Workflow, bool>? firstTurnEligible = null,
    EnginePublishedSourceCache? sourceCache = null) : IWorkflowStartDispatcher
{
    public async ValueTask<WorkflowExecutionStartDispatchResult> DispatchAsync(WorkflowExecutionStartDispatchRequest request,
        WorkflowExecutableReferenceScope requiredScope = WorkflowExecutableReferenceScope.Published,
        WorkflowExecutionCommandDispatchOptions? dispatchOptions = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (requiredScope != WorkflowExecutableReferenceScope.Published || request.RunKind != WorkflowRunKind.PublishedRun ||
            (request.TenantId ?? PersistenceScope.DefaultValue) != persistence.Value)
            throw new InvalidOperationException("The engine execute dispatcher requires a published request bound to this shell.");
        EngineStartIdempotency.Validate(request.IdempotencyKey);
        var correlationId = request.CorrelationId?.Trim();
        if (correlationId is not null && !NativeLabels.Fits(correlationId))
            throw new WorkflowExecutableStartRejectedException(WorkflowExecutableStartRejectionCategory.Input, "InvalidCorrelationId",
                $"The correlation id must be valid text of at most {NativeLabels.MaxValueBytes} bytes in UTF-8.");

        await using var scope = await scopes.CreateAsyncScopeAsync(persistence);
        var services = scope.ServiceProvider;
        var clock = services.GetRequiredService<TimeProvider>();
        var executable = await services.GetRequiredService<IWorkflowExecutableStore>().FindAsync(request.ArtifactId, cancellationToken)
            ?? throw new WorkflowExecutableNotFoundException(request.ArtifactId);
        var sources = new WorkflowExecutableStartSourceResolver(services.GetRequiredService<IWorkflowExecutableSourceReferenceStore>(), clock);
        var authority = services.GetRequiredService<IWorkflowActivationAuthority>();
        var mode = services.GetRequiredService<IRuntimePersistenceModeResolver>().Resolve(executable);
        // Atomic admission re-checks the exact source and slot under FOR SHARE in its commit (#6350): this route takes the
        // slot from the served snapshot and the source from the cache while that snapshot is current, and reads neither here.
        var atomic = fencesPublicationAtAdmission && mode != PersistenceMode.Ephemeral;
        WorkflowExecutableSourceReference source;
        EngineServedSlot published;
        // A remembered source still answers to the resolver's time rules (published, not expired, not deleted) now.
        if (atomic && sourceCache?.Find(persistence.Value, request.ArtifactId, request.SourceSelection, serving) is { } cached &&
            cached.IsLive(clock.GetUtcNow()))
            (source, published) = (cached, Served(cached));
        else
        {
            // The snapshot is read before the resolution, so an entry never outlives a change made while it was resolved.
            var generation = serving.Generation;
            source = await sources.ResolvePublishedAsync(request.ArtifactId, request.SourceSelection, persistence, cancellationToken);
            // Another host can have published it since this one last looked.
            if (FindServed(source) is null &&
                services.GetRequiredService<IWorkflowActivationCoordinator>() is EngineActivationCoordinator { CanRefreshPeerPublications: true } coordinator)
                await coordinator.RefreshPeerPublicationsAsync(cancellationToken);
            published = atomic ? Served(source) : await ReadServedAsync(source);
            if (atomic) sourceCache?.Remember(persistence.Value, request.ArtifactId, request.SourceSelection, source, generation);
        }

        var inputs = WorkflowStartAdmission.ApplyInputContract(executable, request.Inputs,
            services.GetRequiredService<IWorkflowExecutableInputValidator>());
        var policies = services.GetServices<IWorkflowExecutableStartPolicy>().ToArray();
        if (policies is not [var policy])
            throw new InvalidOperationException($"Runtime composition requires exactly one {nameof(IWorkflowExecutableStartPolicy)} registration, but found {policies.Length}.");
        await WorkflowStartAdmission.EnforceStartPolicyAsync(request, executable.Identity, new(persistence.Value), policy, cancellationToken);

        var input = new JsonObject();
        foreach (var (name, value) in inputs) input.Add(name, JsonNode.Parse(value.GetRawText()));

        // Atomic admission rechecks the exact physical source and slot under its commit locks. Inline starts
        // and separate-store admission retain the dispatcher recheck after policy and input work.
        if (!fencesPublicationAtAdmission || mode == PersistenceMode.Ephemeral)
        {
            var selected = await sources.ResolvePublishedAsync(request.ArtifactId, request.SourceSelection, persistence, cancellationToken);
            if (!WorkflowExecutableSourceReferenceComparer.SameSnapshot(source, selected) || await ReadServedAsync(selected) != published)
                throw Rejected();
        }
        else if (serving.Find(published.SlotId) != published) throw Rejected();

        var subjectId = request.Authority.Metadata.GetValueOrDefault("elsa.identity.subject-kind") == "persisted-user"
            ? request.Authority.Metadata.GetValueOrDefault("elsa.identity.subject-id") : null;
        var publication = EngineSourceStamp.Published(source, published, subjectId);
        // Every route below (inline, first turn on the owner, durable admission) births the root with its executable label.
        var spec = WorkflowActor.StartPublished(NativeExecutionModel.Start(published.Workflow, mode.ToString(), input, correlationId), publication)
            with { ExclusiveKey = services.GetRequiredService<WorkflowActivationStrategies>().GetExclusiveKey(published.Workflow, correlationId) };

        var key = request.IdempotencyKey;
        var operationId = key is null ? Guid.NewGuid().ToString("N") : EngineStartIdempotency.OperationId(persistence.Value, request.ArtifactId, key);
        var provenance = WorkflowExecutableSourceProvenance.From(source);
        if (mode == PersistenceMode.Ephemeral)
        {
            // An inline start keeps no durable receipt, so it cannot honour a key.
            if (inline is null || key is not null) return Result(operationId, executable.Identity, provenance, new(AdmissionOutcome.Refused),
                clock.GetUtcNow(), key is null ? "EphemeralPublishedStartUnavailable" : EngineStartIdempotency.RequiresDurableStartReason);
            var outcome = await inline(operationId, spec, published.Workflow, cancellationToken);
            return InlineResult(operationId, executable.Identity, provenance, outcome, clock.GetUtcNow());
        }
        if (durableInline is not null && mode == PersistenceMode.Balanced && published.Workflow.Recording is null &&
            (firstTurnEligible ?? IsOwnerFirstBurst)(published.Workflow))
        {
            // The outer envelope selects execution on the local owner. The stamped workflow itself remains Balanced.
            var outcome = await durableInline(operationId, spec, published.Workflow, cancellationToken);
            // Unavailable: nothing ran. Refused: nothing was recorded, although the burst may have run. An eligible
            // burst has no external effect, so durable admission takes the same operation: it records the run, answers
            // Duplicate from the receipt of an earlier attempt, or refuses for a reason of its own. A refusal that
            // names an admission limit stays the answer: the node is shedding load, and a second route would undo that.
            if (outcome.Disposition is not (InlineStartDisposition.Unavailable or InlineStartDisposition.Refused) ||
                outcome is { Disposition: InlineStartDisposition.Refused, RefusalReason: not null })
                return InlineResult(operationId, executable.Identity, provenance, outcome, clock.GetUtcNow());
        }
        var receipt = await start(operationId, spec, cancellationToken);
        // The commit refused the remembered target: the next start resolves its source again.
        if (atomic && receipt is { Outcome: AdmissionOutcome.Refused, Reason: RefusalReason.TargetMismatch })
            sourceCache?.Forget(persistence.Value, request.ArtifactId, request.SourceSelection);
        return Result(operationId, executable.Identity, provenance, receipt, clock.GetUtcNow(),
            key is not null && receipt.Reason == RefusalReason.Conflict ? EngineStartIdempotency.ConflictReason : null);

        // The served slot a source selects, from the served snapshot alone.
        EngineServedSlot Served(WorkflowExecutableSourceReference reference) => FindServed(reference) ?? throw Rejected();

        EngineServedSlot? FindServed(WorkflowExecutableSourceReference reference)
        {
            if (reference is not { SlotId: { } slotId, ActivationId: { } activation } ||
                reference.SourceReferenceId != WorkflowActivationReferenceIdentity.Create(activation) ||
                serving.Find(slotId) is not { } served || served.DefinitionId != reference.DefinitionId ||
                served.Workflow.Definition != reference.DefinitionId || served.ActivationId != activation ||
                served.Workflow.Id != executable.Identity.ArtifactId ||
                NativeExecutableMapper.ReadMaterialSelection(served.Workflow.ExecutableSelection, request.ArtifactId) != executable.Identity)
                return null;
            return served;
        }

        // The served slot, confirmed against the stored slot: the routes whose commit does not re-check it.
        async ValueTask<EngineServedSlot> ReadServedAsync(WorkflowExecutableSourceReference reference)
        {
            var served = Served(reference);
            var current = await authority.FindAsync(reference.DefinitionId, served.SlotName, cancellationToken);
            if (!served.IsNamedBy(current) || serving.Find(served.SlotId) != served)
                throw Rejected();
            return served;
        }

        WorkflowExecutableReferenceRejectedException Rejected() => new(request.ArtifactId, requiredScope,
            WorkflowExecutableReferenceRejectionReason.NoLiveReference);
    }

    private const int FirstBurstNodes = 32;
    private const int FirstBurstLiteralLength = 4_096;

    /// <summary>
    /// Whether the first burst may run on the local owner before the run is recorded. Every activity declares
    /// the effect-free or timer-only trait, can be replayed, runs in the foreground and has no credential references.
    /// Every input is a short literal: the burst evaluates no expression, its only effect outside the workflow's state is a
    /// timer of its own, and it can run a second time on durable admission without a difference anyone outside can
    /// observe. It ends Finished, or it waits on a timer that commits with it. A burst that ends otherwise (a literal of
    /// the wrong kind faults, two branches each wait on a timer) is not committed on the owner and durable admission
    /// records it. Loops and anything that sends, calls out or waits on something else are not declared and stay out.
    /// </summary>
    internal static bool IsOwnerFirstBurst(Workflow workflow) =>
        workflow.Nodes.Count is > 0 and <= FirstBurstNodes && workflow.Nodes.Values.All(node =>
            node.CanRunBeforeRecord && node.Inputs.Values.All(IsShortLiteral));

    private static bool IsShortLiteral(Binding binding) => binding is LiteralBinding { Value: var literal } && literal switch
    {
        null => true,
        JsonValue value when value.TryGetValue<string>(out var text) => text.Length <= FirstBurstLiteralLength,
        JsonValue value => value.ToJsonString().Length <= FirstBurstLiteralLength,
        _ => false
    };

    internal static WorkflowExecutionStartDispatchResult Result(string operationId, WorkflowExecutableIdentity material,
        WorkflowExecutableSourceProvenance source, Admission admission, DateTimeOffset recordedAt, string? refusal = null,
        WorkflowTestRunHeldReply? heldReply = null)
    {
        var pressure = admission is { Outcome: AdmissionOutcome.Refused,
            Reason: RefusalReason.RateLimited or RefusalReason.NodeBusy or RefusalReason.InboxFull };
        var (status, id) = admission switch
        {
            { Outcome: AdmissionOutcome.Accepted, Actor: { } actor } => (WorkflowExecutionCommandDispatchStatus.Accepted, actor.Id),
            { Outcome: AdmissionOutcome.Duplicate, Actor: { } actor } => (WorkflowExecutionCommandDispatchStatus.Duplicate, actor.Id),
            { Outcome: AdmissionOutcome.Refused } => (pressure ? WorkflowExecutionCommandDispatchStatus.Deferred :
                WorkflowExecutionCommandDispatchStatus.Rejected, operationId),
            _ => throw new InvalidOperationException("The workflow engine returned an invalid start receipt.")
        };
        var reason = admission.Outcome == AdmissionOutcome.Refused ? refusal ?? admission.Reason?.ToString() ?? "StartRefused" : null;
        var metadata = admission switch
        {
            _ when pressure => new Dictionary<string, string>
            {
                [RuntimeMetadataKeys.DispatchShed] = "true",
                [RuntimeMetadataKeys.DispatchRetryAfterSeconds] = RetrySeconds(admission.RetryAfter)
            },
            { Reason: RefusalReason.AlreadyRunning, Actor: { } active } => new Dictionary<string, string>
            {
                [RuntimeMetadataKeys.ActiveRunId] = active.Id
            },
            _ => null
        };
        return CreateResult(operationId, id, material, source, status, recordedAt, reason, metadata, heldReply);
    }

    internal static WorkflowExecutionStartDispatchResult InlineResult(string operationId, WorkflowExecutableIdentity material,
        WorkflowExecutableSourceProvenance source, InlineStartOutcome outcome, DateTimeOffset recordedAt,
        WorkflowTestRunHeldReply? heldReply = null)
    {
        var (status, reason) = outcome.Disposition switch
        {
            InlineStartDisposition.Volatile or InlineStartDisposition.Committed when outcome.Status == ActorStatus.Faulted =>
                (WorkflowExecutionCommandDispatchStatus.AcceptedButFaulted, "WorkflowFaulted"),
            InlineStartDisposition.Volatile or InlineStartDisposition.Committed => (WorkflowExecutionCommandDispatchStatus.Accepted, null),
            InlineStartDisposition.Refused => (WorkflowExecutionCommandDispatchStatus.Rejected, outcome.RefusalReason?.ToString() ?? "InlineStartRefused"),
            InlineStartDisposition.Unavailable => (WorkflowExecutionCommandDispatchStatus.Deferred, outcome.RefusalReason?.ToString() ?? nameof(RefusalReason.NodeBusy)),
            InlineStartDisposition.Unknown => (WorkflowExecutionCommandDispatchStatus.Deferred, "InlineStartOutcomeUnknown"),
            _ => throw new InvalidOperationException("The workflow engine returned an invalid inline outcome.")
        };
        var hasRun = outcome.Disposition == InlineStartDisposition.Committed;
        if (hasRun != outcome.Actor.HasValue) throw new InvalidOperationException("Only a committed inline outcome has an actor.");
        var id = outcome.Actor?.Id ?? operationId;
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [RuntimeMetadataKeys.EnginePersistenceOutcome] = outcome.Disposition.ToString()
        };
        if (outcome.Status is { } actorStatus) metadata[RuntimeMetadataKeys.EngineStartActorStatus] = actorStatus.ToString();
        if (outcome.Disposition == InlineStartDisposition.Unavailable)
        {
            metadata[RuntimeMetadataKeys.DispatchShed] = "true";
            metadata[RuntimeMetadataKeys.DispatchRetryAfterSeconds] = RetrySeconds(outcome.RetryAfter);
        }
        return CreateResult(operationId, id, material, source, status, recordedAt, reason, metadata, heldReply);
    }

    private static string RetrySeconds(TimeSpan? retryAfter) =>
        Math.Ceiling(Math.Clamp(retryAfter?.TotalSeconds ?? 1, 1, int.MaxValue)).ToString(CultureInfo.InvariantCulture);

    private static WorkflowExecutionStartDispatchResult CreateResult(string operationId, string id, WorkflowExecutableIdentity material,
        WorkflowExecutableSourceProvenance source, WorkflowExecutionCommandDispatchStatus status, DateTimeOffset recordedAt,
        string? reason, IReadOnlyDictionary<string, string>? metadata, WorkflowTestRunHeldReply? heldReply = null) =>
        new(id, material, new(operationId, id, status, recordedAt, reason, metadata), source)
            { TestRunHeldReply = heldReply };
}
