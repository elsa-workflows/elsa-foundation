using Elsa.Tasks.Schedules;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Scheduling.Options;
using Elsa.Workflows.Runtime.Services.Claims;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Runtime.Scheduling;

/// <summary>
/// Recurring background pump that fires due <see cref="RecurringTriggerSchedule"/>s. Each tick runs one
/// bounded sweep: it claims at most <see cref="RecurringTriggerPumpOptions.MaxSchedulesPerTick"/> due occurrences
/// and, for each, dispatches the schedule's start stimulus through <see cref="IStimulusRouter"/> in
/// <see cref="StimulusRoutingMode.StartOnly"/> mode — starting a new workflow instance with no execution id,
/// the piece the resume-oriented durable-timer pump cannot do.
/// </summary>
/// <remarks>
/// <para>
/// <b>Owner-scoped dispatch.</b> A stimulus hash is a pure function of the authored interval/cron literal, so two
/// published workflows that authored the same literal share one (StimulusType, StimulusHash) pair. The router's
/// start path intentionally fans an externally-sent stimulus out to every matching artifact — correct for events,
/// but a recurring schedule is owned by exactly one trigger node: hash-broadcasting a fire would start every
/// same-literal workflow on EVERY schedule's cadence (double-starts per cycle). The pump therefore resolves the
/// binding the schedule owns — matching artifact, trigger node, and activation scope — and dispatches with that
/// binding pre-matched (<see cref="StimulusDispatchRequest.MatchedTriggerBindings"/>), so a fire starts only the
/// workflow whose publish wrote the schedule.
/// </para>
/// <para>
/// <b>At least once per occurrence (#2198).</b> The occurrence is recorded as in flight before it is routed: the pump
/// claims it (<see cref="IRecurringTriggerScheduleStore.ClaimDueAsync"/>) under a fenced lease of
/// <see cref="RecurringTriggerPumpOptions.ClaimVisibilityTimeout"/>, which leaves the cursor on the occurrence, and moves
/// the cursor past it only by settling the claim after the route returned. Nothing else drops it. A node that dies after
/// claiming, before or after routing, leaves the claim to lapse, and a peer then fires the occurrence again. A route that
/// throws, or that finds no binding owned by the schedule (index drift mid-republish), releases the claim with a
/// geometric backoff capped at <see cref="RecurringTriggerPumpOptions.MaxBackoffInterval"/>, so the occurrence is retried
/// rather than skipped. Each claim is renewed immediately before its route (<see cref="FencedClaimLease{TClaim}"/>), and also
/// while it routes when a persistence scope factory is available (each renewal in its own scope; schedules may then route
/// concurrently up to <see cref="RecurringTriggerPumpOptions.MaxConcurrentDispatches"/>), and a
/// claim lost before the route, or found stale when settling or releasing, is logged and skipped without ending the sweep.
/// </para>
/// <para>
/// <b>Start once per occurrence.</b> Every fire of one occurrence carries the same idempotency key,
/// <see cref="RecurringTriggerSchedule.BuildOccurrenceKey"/>, so the router starts it as a keyed start
/// (<see cref="KeyedWorkflowStartIdentity"/>, #2195): a repeated fire, on any node and after any restart, converges on
/// the execution the first fire started instead of starting another. A slot-scoped schedule's key names its trigger, not
/// its publication, and starts under the artifact-free <see cref="StimulusStartKeyScope.Occurrence"/>, so the fire of an
/// occurrence a republish carried over to the new publication converges on a start the replaced publication already made.
/// </para>
/// <para>
/// <b>Exhausted Cron.</b> When a schedule has no occurrence after the one in its cursor, that last occurrence is still
/// routed under its claim, and the schedule is deleted only once the route returned. A failed route is released and retried
/// like any other. A delete the store refuses because a republish deactivated the schedule meanwhile is logged like a lost
/// claim, since the replacement's fire of that occurrence converges on the same key.
/// </para>
/// <para>
/// <b>Missed-occurrence policy — no catch-up.</b> A schedule is due when its
/// <see cref="RecurringTriggerSchedule.NextOccurrence"/> is at or before the wake instant. Settling moves the cursor to
/// the first occurrence strictly after <i>now</i> (via <see cref="IRecurringScheduleCalculator"/>), so the occurrence in
/// the cursor fires, and the occurrences that elapsed while the pump was down, or while a failing occurrence was being
/// retried, are not replayed.
/// </para>
/// <para>
/// <b>Whole-sweep backoff.</b> Comes from <see cref="BackoffSweepWorkerTask"/>: a sweep that throws is caught,
/// logged, and never rethrown; consecutive failures widen the schedule interval geometrically up to
/// <see cref="RecurringTriggerPumpOptions.MaxBackoffInterval"/>, and the first clean sweep resets it.
/// </para>
/// </remarks>
public sealed class RecurringTriggerPumpTask : BackoffSweepWorkerTask
{
    private const string PumpRequestedBy = "runtime.recurring-trigger";

    private readonly IPersistenceScopeRunner? _scopeRunner;
    private readonly bool _resourceOwnedOnly;
    private readonly IRecurringTriggerScheduleStore? _store;
    private readonly IWorkflowTriggerBindingStore? _bindingStore;
    private readonly IStimulusRouter? _router;
    private readonly IRecurringScheduleCalculator? _calculator;
    private readonly IReadOnlyList<IStandaloneScheduleSource> _resourceSources = [];
    private readonly IOptions<RecurringTriggerPumpOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly string _claimOwnerId = $"recurring-trigger-pump:{Guid.NewGuid():N}";

    [ActivatorUtilitiesConstructor]
    public RecurringTriggerPumpTask(
        IPersistenceScopeRunner scopeRunner,
        IOptions<RecurringTriggerPumpOptions> options,
        TimeProvider timeProvider,
        ILogger<RecurringTriggerPumpTask> logger)
        : this(options, timeProvider, logger)
    {
        ArgumentNullException.ThrowIfNull(scopeRunner);
        _scopeRunner = scopeRunner;
    }

    internal RecurringTriggerPumpTask(
        IPersistenceScopeRunner scopeRunner,
        IOptions<RecurringTriggerPumpOptions> options,
        TimeProvider timeProvider,
        ILogger<RecurringTriggerPumpTask> logger,
        bool resourceOwnedOnly) : this(scopeRunner, options, timeProvider, logger) =>
        _resourceOwnedOnly = resourceOwnedOnly;

    /// <summary>Direct-construction seam retained for focused pump tests and custom hosts.</summary>
    public RecurringTriggerPumpTask(
        IRecurringTriggerScheduleStore store,
        IWorkflowTriggerBindingStore bindingStore,
        IStimulusRouter router,
        IRecurringScheduleCalculator calculator,
        IOptions<RecurringTriggerPumpOptions> options,
        TimeProvider timeProvider,
        ILogger<RecurringTriggerPumpTask> logger)
        : this(options, timeProvider, logger)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(bindingStore);
        ArgumentNullException.ThrowIfNull(router);
        ArgumentNullException.ThrowIfNull(calculator);

        _store = store;
        _bindingStore = bindingStore;
        _router = router;
        _calculator = calculator;
    }

    /// <summary>Direct host seam for the same pump with its installed resource-owned source module.</summary>
    public RecurringTriggerPumpTask(IRecurringTriggerScheduleStore store, IWorkflowTriggerBindingStore bindingStore,
        IStimulusRouter router, IRecurringScheduleCalculator calculator, IOptions<RecurringTriggerPumpOptions> options,
        TimeProvider timeProvider, ILogger<RecurringTriggerPumpTask> logger, IStandaloneScheduleSource resourceSource)
        : this(store, bindingStore, router, calculator, options, timeProvider, logger) => _resourceSources = [resourceSource];

    private RecurringTriggerPumpTask(
        IOptions<RecurringTriggerPumpOptions> options,
        TimeProvider timeProvider,
        ILogger<RecurringTriggerPumpTask> logger)
        : base(logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _options = options;
        _timeProvider = timeProvider;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_options.Value.MaxConcurrentDispatches);
        if (_options.Value.ClaimVisibilityTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "Recurring-trigger claim visibility timeout must be greater than zero.");
    }

    protected override TimeSpan SweepInterval => _options.Value.SweepInterval;

    protected override TimeSpan MaxBackoffInterval => _options.Value.MaxBackoffInterval;

    protected override async Task SweepAsync(CancellationToken cancellationToken)
    {
        var options = _options.Value;
        var now = _timeProvider.GetUtcNow();

        if (_scopeRunner is null)
        {
            await SweepAsync(new PersistenceScope(PersistenceScope.DefaultValue), _store!, _bindingStore!, _router!, _calculator!, options, now, cancellationToken, resourceSources: _resourceSources);
        }
        else
        {
            await _scopeRunner.RunAsync(async (persistenceScope, operationScope, operationCancellationToken) =>
            {
                await SweepAsync(
                    persistenceScope,
                    operationScope.ServiceProvider.GetRequiredService<IRecurringTriggerScheduleStore>(),
                    GetWorkflowDependency<IWorkflowTriggerBindingStore>(operationScope.ServiceProvider),
                    GetWorkflowDependency<IStimulusRouter>(operationScope.ServiceProvider),
                    operationScope.ServiceProvider.GetRequiredService<IRecurringScheduleCalculator>(),
                    options,
                    now,
                    operationCancellationToken,
                    operationScope.ServiceProvider.GetService<IPersistenceOperationScopeFactory>(),
                    operationScope.ServiceProvider.GetService<IRuntimeAdmissionLoadSignal>(),
                    operationScope.ServiceProvider.GetServices<IStandaloneScheduleSource>().ToArray());
            }, cancellationToken);
        }
    }

    private T? GetWorkflowDependency<T>(IServiceProvider services) where T : class =>
        _resourceOwnedOnly ? null : services.GetRequiredService<T>();

    protected override void OnSweepFailed(Exception exception, int consecutiveFailures, TimeSpan backoffInterval) =>
        Logger.LogError(
            exception,
            "Recurring-trigger sweep failed ({ConsecutiveFailures} consecutive); backing off to {Interval}",
            consecutiveFailures,
            backoffInterval);

    private async Task SweepAsync(
        PersistenceScope persistenceScope,
        IRecurringTriggerScheduleStore store,
        IWorkflowTriggerBindingStore? bindingStore,
        IStimulusRouter? router,
        IRecurringScheduleCalculator calculator,
        RecurringTriggerPumpOptions options,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        IPersistenceOperationScopeFactory? scopeFactory = null,
        IRuntimeAdmissionLoadSignal? loadSignal = null,
        IReadOnlyList<IStandaloneScheduleSource>? resourceSources = null)
    {
        var request = new RecurringTriggerOccurrenceClaimRequest(_claimOwnerId, now, options.ClaimVisibilityTimeout, options.MaxSchedulesPerTick);
        var claims = _resourceOwnedOnly
            ? await store.ClaimDueResourceOccurrencesAsync(request, cancellationToken)
            : await store.ClaimDueAsync(request, cancellationToken);
        async ValueTask<RecurringTriggerOccurrenceClaim?> RenewAsync(RecurringTriggerOccurrenceClaim claim, DateTimeOffset at,
            TimeSpan visibility, CancellationToken ct)
        {
            if (scopeFactory is null)
                return await store.RenewClaimAsync(claim, at, visibility, ct);
            await using var scope = await scopeFactory.CreateAsync(persistenceScope, ct);
            return await scope.ServiceProvider.GetRequiredService<IRecurringTriggerScheduleStore>().RenewClaimAsync(claim, at, visibility, ct);
        }
        var lease = new FencedClaimLease<RecurringTriggerOccurrenceClaim>(RenewAsync, options.ClaimVisibilityTimeout, _timeProvider);
        var fired = 0;
        if (scopeFactory is not null && options.MaxConcurrentDispatches > 1)
        {
            await Parallel.ForEachAsync(claims.GroupBy(x => x.Schedule.ScheduleId, StringComparer.Ordinal),
                new ParallelOptions { MaxDegreeOfParallelism = options.MaxConcurrentDispatches, CancellationToken = cancellationToken },
                async (group, ct) =>
                {
                    foreach (var claim in group)
                    {
                        await using var scope = await scopeFactory.CreateAsync(persistenceScope, ct);
                        if (await FireAsync(scope.ServiceProvider.GetRequiredService<IRecurringTriggerScheduleStore>(),
                                GetWorkflowDependency<IWorkflowTriggerBindingStore>(scope.ServiceProvider),
                                GetWorkflowDependency<IStimulusRouter>(scope.ServiceProvider),
                                scope.ServiceProvider.GetRequiredService<IRecurringScheduleCalculator>(),
                                lease, claim, options, now, ct, loadSignal, keepRenewing: true,
                                resourceSources: scope.ServiceProvider.GetServices<IStandaloneScheduleSource>().ToArray(), persistenceScope: persistenceScope))
                            Interlocked.Increment(ref fired);
                    }
                });
        }
        else
        {
            foreach (var claim in claims)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await FireAsync(store, bindingStore, router, calculator, lease, claim, options, now, cancellationToken,
                        loadSignal, keepRenewing: scopeFactory is not null, resourceSources: resourceSources, persistenceScope: persistenceScope))
                    fired++;
            }
        }

        if (fired > 0 && Logger.IsEnabled(LogLevel.Debug))
            Logger.LogDebug("Recurring-trigger sweep fired {Fired}/{DueCount} claimed occurrence(s)", fired, claims.Count);
    }

    // Returns true when the claimed occurrence was routed. A per-occurrence failure never escapes the sweep; it leaves the
    // occurrence in the cursor to be fired again.
    private async Task<bool> FireAsync(
        IRecurringTriggerScheduleStore store,
        IWorkflowTriggerBindingStore? bindingStore,
        IStimulusRouter? router,
        IRecurringScheduleCalculator calculator,
        FencedClaimLease<RecurringTriggerOccurrenceClaim> lease,
        RecurringTriggerOccurrenceClaim claim,
        RecurringTriggerPumpOptions options,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        IRuntimeAdmissionLoadSignal? loadSignal = null,
        bool keepRenewing = false,
        IReadOnlyList<IStandaloneScheduleSource>? resourceSources = null,
        PersistenceScope? persistenceScope = null)
    {
        var schedule = claim.Schedule;
        if (_resourceOwnedOnly && schedule.Resource is null)
            throw new InvalidDataException("A resource recurrence claim returned a workflow-owned occurrence.");
        DateTimeOffset? next;
        try
        {
            next = schedule.Resource is { } resource
                ? calculator.ComputeNext(schedule.Kind, schedule.Expression, now, resource.TimeZoneId)
                : calculator.ComputeNext(schedule.Kind, schedule.Expression, now);
        }
        catch (Exception exception)
        {
            if (schedule.Resource is not null)
            {
                Logger.LogError(exception, "Resource schedule '{ScheduleId}' cannot calculate its next firing; its one occurrence is retained for retry", schedule.ScheduleId);
                await ReleaseAsync(store, claim, options, now, cancellationToken);
                return false;
            }
            // A schedule whose expression no longer parses cannot advance; drop it so it does not jam the sweep.
            Logger.LogError(exception, "Recurring schedule '{ScheduleId}' has an invalid expression; deleting it", schedule.ScheduleId);
            await store.DeleteAsync(schedule.ScheduleId, cancellationToken);
            return false;
        }

        // A null next means the Cron is exhausted: the occurrence in the cursor is its last. It is still routed under the
        // claim below, and the schedule is removed only after that, rather than left perpetually due.
        async ValueTask<RouteOutcome> RouteChargedAsync(CancellationToken ct)
        {
            using var charge = loadSignal is { HasAmbientCharge: false } ? loadSignal.OpenCharge() : null;
            if (schedule.Resource is not null)
            {
                var matches = (resourceSources ?? []).Where(source => source.Supports(schedule.Resource.SourceTypeKey, schedule.Resource.SourceFamily)).ToArray();
                if (matches.Length != 1) throw new NotSupportedException("The resource schedule requires exactly one installed owner for its source family.");
                var accepted = await matches[0].AdmitAsync(persistenceScope ?? schedule.Resource.Scope, claim, ct);
                if (accepted.Item.StandaloneIngress is null || accepted.Item.SubscriptionDelivery?.Recipients.Count is not > 0)
                    throw new InvalidDataException("A resource occurrence cannot advance without a positive accepted source cohort.");
                StandaloneScheduleAuthority.Validate(claim, accepted.Item.StandaloneIngress);
                return RouteOutcome.Routed;
            }
            return await RouteAsync(bindingStore!, router!, schedule, ct);
        }
        // Custom direct hosts may share the renewal store's context with routing, so retain renew-before-only there.
        var run = keepRenewing
            ? await lease.RunRenewingAsync(claim, RouteChargedAsync, cancellationToken)
            : await lease.RunAsync(claim, RouteChargedAsync, cancellationToken);

        switch (run.Status)
        {
            case FencedClaimRunStatus.LostBeforeSideEffect:
            case FencedClaimRunStatus.LostDuringSideEffect:
                LogClaimLost(claim, "renew before routing", run.Exception);
                return false;

            case FencedClaimRunStatus.Faulted:
                Logger.LogError(
                    run.Exception,
                    "Recurring schedule '{ScheduleId}' start dispatch for occurrence {Occurrence} threw; the occurrence is kept and retried after backoff",
                    schedule.ScheduleId,
                    schedule.NextOccurrence);
                var failureReason = schedule.Resource is null ? (RecurringTriggerScheduleFailureReason?)null
                    : run.Exception is StandaloneTriggerAdmissionRefusedException { Code: "no-eligible-subscribers" }
                        ? RecurringTriggerScheduleFailureReason.NoEligibleSubscribers
                        : RecurringTriggerScheduleFailureReason.AdmissionUnavailable;
                await ReleaseAsync(store, run.Claim, options, now, cancellationToken, failureReason);
                return false;
        }

        if (run.Result == RouteOutcome.Shed)
        {
            // Admission shed the start at capacity (#2548): nothing was written and the occurrence key is unconsumed, so
            // settling would lose the occurrence. It is kept and retried after backoff, like any other undelivered start.
            Logger.LogWarning(
                "Recurring schedule '{ScheduleId}' occurrence {Occurrence} was refused by runtime admission at capacity; the occurrence is kept and retried after backoff",
                schedule.ScheduleId,
                schedule.NextOccurrence);
            await ReleaseAsync(store, run.Claim, options, now, cancellationToken);
            return false;
        }

        if (run.Result == RouteOutcome.NoOwnedBinding)
        {
            // Index drift (e.g. mid-republish): the occurrence is kept rather than hash-broadcast to whatever other
            // artifacts share the stimulus hash, and is retried against the refreshed index after backoff.
            Logger.LogWarning(
                "Recurring schedule '{ScheduleId}' is due but no trigger binding is owned by artifact '{ArtifactId}' node '{ExecutableNodeId}'; the occurrence is kept and retried after backoff",
                schedule.ScheduleId,
                schedule.ArtifactId,
                schedule.ExecutableNodeId);
            await ReleaseAsync(store, run.Claim, options, now, cancellationToken);
            return false;
        }

        if (schedule.Resource is { } owner)
        {
            try
            {
                var currentTime = _timeProvider.GetUtcNow();
                var afterAccepted = currentTime > schedule.NextOccurrence ? currentTime : schedule.NextOccurrence;
                next = calculator.ComputeNext(schedule.Kind, schedule.Expression, afterAccepted, owner.TimeZoneId)?.ToUniversalTime();
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, "Resource schedule '{ScheduleId}' accepted its frozen cohort but cannot advance; retry retains that same source key", schedule.ScheduleId);
                await ReleaseAsync(store, run.Claim, options, _timeProvider.GetUtcNow(), cancellationToken);
                return false;
            }
            if (next is null)
            {
                if (!await store.ExhaustClaimAsync(run.Claim, cancellationToken)) LogClaimLost(run.Claim, "exhaust resource occurrence", null);
                return true;
            }
        }

        if (next is null)
        {
            Logger.LogInformation(
                "Recurring schedule '{ScheduleId}' fired its last occurrence {Occurrence}; its expression has no later one, so it is deleted",
                schedule.ScheduleId,
                schedule.NextOccurrence);
            try
            {
                await store.DeleteAsync(schedule.ScheduleId, cancellationToken);
            }
            catch (InvalidOperationException exception)
            {
                // A republish deactivated the schedule while the last occurrence was routing, and a store refuses to delete
                // a schedule of an inactive activation. The replacement holds the occurrence now, as when a claim is lost.
                LogClaimLost(claim, "delete", exception);
            }

            return true;
        }

        if (!await store.SettleClaimAsync(run.Claim, next.Value, cancellationToken))
            LogClaimLost(claim, "settle", exception: null);
        return true;
    }

    private enum RouteOutcome
    {
        Routed,
        NoOwnedBinding,
        Shed
    }

    // Routes the occurrence through the schedule's own binding.
    private static async ValueTask<RouteOutcome> RouteAsync(
        IWorkflowTriggerBindingStore bindingStore,
        IStimulusRouter router,
        RecurringTriggerSchedule schedule,
        CancellationToken cancellationToken)
    {
        // Owner scoping: the stimulus hash is shared by every workflow that authored the same literal, so the fire must
        // carry the schedule's OWN binding rather than let the router hash-broadcast the start.
        var ownedBindings = await ResolveOwnedBindingsAsync(bindingStore, schedule, cancellationToken);
        if (ownedBindings.Count == 0)
            return RouteOutcome.NoOwnedBinding;

        var request = new StimulusDispatchRequest(
            stimulusType: schedule.StimulusType!,
            stimulusHash: schedule.StimulusHash!,
            mode: StimulusRoutingMode.StartOnly,
            idempotencyKey: schedule.BuildOccurrenceKey(),
            requestedBy: PumpRequestedBy,
            matchedTriggerBindings: ownedBindings,
            // A slot-scoped key names the trigger across publications, so its start is not scoped to this artifact (#2198).
            startKeyScope: schedule.SlotId is null ? StimulusStartKeyScope.Artifact : StimulusStartKeyScope.Occurrence);

        var result = await router.RouteAsync(request, cancellationToken);
        return result.ShedStartCount > 0 ? RouteOutcome.Shed : RouteOutcome.Routed;
    }

    private async Task ReleaseAsync(
        IRecurringTriggerScheduleStore store,
        RecurringTriggerOccurrenceClaim claim,
        RecurringTriggerPumpOptions options,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        RecurringTriggerScheduleFailureReason? failureReason = null)
    {
        var delay = ComputeBackoff(options.SweepInterval, options.MaxBackoffInterval, checked(claim.FailureCount + 1));
        var released = failureReason is { } reason
            ? await store.ReleaseClaimWithFailureAsync(claim, now.Add(delay), reason, cancellationToken)
            : await store.ReleaseClaimAsync(claim, now.Add(delay), cancellationToken);
        if (!released)
            LogClaimLost(claim, "release", exception: null);
    }

    // Warning, not Error: another claimant holds the occurrence and fires it, so nothing is lost. It is still worth seeing,
    // because it means a fire outlasted the claim visibility timeout or the schedule changed while it was in flight.
    private void LogClaimLost(RecurringTriggerOccurrenceClaim claim, string transition, Exception? exception) =>
        Logger.LogWarning(
            exception,
            "Recurring schedule '{ScheduleId}' lost its claim on occurrence {Occurrence} during '{Transition}'; skipping it and leaving successor-owned state untouched",
            claim.Schedule.ScheduleId,
            claim.Schedule.NextOccurrence,
            transition);

    // The binding the schedule owns: same artifact, same trigger node, and same activation scope (named slots may
    // share one artifact, so an activation-scoped schedule must not start through another slot's binding). The
    // stimulus identity is already the query key. Normally exactly one binding survives the filter.
    private static async Task<IReadOnlyList<WorkflowTriggerBinding>> ResolveOwnedBindingsAsync(
        IWorkflowTriggerBindingStore bindingStore,
        RecurringTriggerSchedule schedule,
        CancellationToken cancellationToken)
    {
        var matches = await bindingStore.ListAllByStimulusAsync(schedule.StimulusType!, schedule.StimulusHash!, cancellationToken);
        return matches
            .Where(binding =>
                StringComparer.Ordinal.Equals(binding.ArtifactId, schedule.ArtifactId) &&
                StringComparer.Ordinal.Equals(binding.ExecutableNodeId, schedule.ExecutableNodeId) &&
                StringComparer.Ordinal.Equals(binding.ActivationId, schedule.ActivationId) &&
                StringComparer.Ordinal.Equals(binding.SlotId, schedule.SlotId))
            .ToArray();
    }
}
