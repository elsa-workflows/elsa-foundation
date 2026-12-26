using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Tasks.Schedules;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Scheduling.Options;
using Elsa.Workflows.Runtime.Services.Claims;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Runtime.Scheduling;

/// <summary>
/// Recurring background pump that fires the due <see cref="RecurringTriggerSchedule"/>s of standalone triggers. Each tick
/// runs one bounded sweep: it claims at most <see cref="RecurringTriggerPumpOptions.MaxSchedulesPerTick"/> due occurrences and
/// hands each to the <see cref="IStandaloneScheduleSource"/> that owns its source family. The schedules of published
/// workflows are fired by the workflow kernel, not by this pump.
/// </summary>
/// <remarks>
/// <para>
/// <b>At least once per occurrence.</b> The occurrence is recorded as in flight before it is handed over: the pump claims it
/// under a fenced lease of <see cref="RecurringTriggerPumpOptions.ClaimVisibilityTimeout"/>, which leaves the cursor on the
/// occurrence, and moves the cursor past it only by settling the claim after the source accepted it. A node that dies after
/// claiming leaves the claim to lapse, and a peer then fires the occurrence again. A source that throws releases the claim
/// with a geometric backoff capped at <see cref="RecurringTriggerPumpOptions.MaxBackoffInterval"/>, so the occurrence is
/// retried rather than skipped. Each claim is renewed immediately before and while its source runs
/// (<see cref="FencedClaimLease{TClaim}"/>), each time in a scope of its own; a claim lost meanwhile is logged and skipped
/// without ending the sweep. Every fire of one occurrence carries the same key,
/// <see cref="RecurringTriggerSchedule.BuildOccurrenceKey"/>, so a repeated fire converges on the first.
/// </para>
/// <para>
/// <b>Exhausted Cron.</b> When a schedule has no occurrence after the one in its cursor, that last occurrence is still
/// handed over under its claim, and the schedule is exhausted only once it was accepted.
/// </para>
/// <para>
/// <b>Missed-occurrence policy: no catch-up.</b> A schedule is due when its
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
internal sealed class RecurringTriggerPumpTask : BackoffSweepWorkerTask
{
    private readonly IPersistenceScopeRunner _scopeRunner;
    private readonly RecurringTriggerPumpOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly string _claimOwnerId = $"recurring-trigger-pump:{Guid.NewGuid():N}";

    public RecurringTriggerPumpTask(
        IPersistenceScopeRunner scopeRunner,
        IOptions<RecurringTriggerPumpOptions> options,
        TimeProvider timeProvider,
        ILogger<RecurringTriggerPumpTask> logger)
        : base(logger)
    {
        _scopeRunner = scopeRunner;
        _options = options.Value;
        _timeProvider = timeProvider;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_options.MaxConcurrentDispatches);
        if (_options.ClaimVisibilityTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "Recurring-trigger claim visibility timeout must be greater than zero.");
    }

    protected override TimeSpan SweepInterval => _options.SweepInterval;

    protected override TimeSpan MaxBackoffInterval => _options.MaxBackoffInterval;

    protected override async Task SweepAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        await _scopeRunner.RunAsync((persistenceScope, operationScope, operationCancellationToken) =>
            SweepAsync(persistenceScope, operationScope.ServiceProvider, now, operationCancellationToken), cancellationToken);
    }

    protected override void OnSweepFailed(Exception exception, int consecutiveFailures, TimeSpan backoffInterval) =>
        Logger.LogError(
            exception,
            "Recurring-trigger sweep failed ({ConsecutiveFailures} consecutive); backing off to {Interval}",
            consecutiveFailures,
            backoffInterval);

    private async ValueTask SweepAsync(PersistenceScope persistenceScope, IServiceProvider services, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var claims = await services.GetRequiredService<IRecurringTriggerScheduleStore>().ClaimDueResourceOccurrencesAsync(
            new(_claimOwnerId, now, _options.ClaimVisibilityTimeout, _options.MaxSchedulesPerTick), cancellationToken);
        var scopeFactory = services.GetRequiredService<IPersistenceOperationScopeFactory>();
        var lease = new FencedClaimLease<RecurringTriggerOccurrenceClaim>(async (claim, at, visibility, ct) =>
        {
            await using var scope = await scopeFactory.CreateAsync(persistenceScope, ct);
            return await scope.ServiceProvider.GetRequiredService<IRecurringTriggerScheduleStore>().RenewClaimAsync(claim, at, visibility, ct);
        }, _options.ClaimVisibilityTimeout, _timeProvider);
        var fired = 0;
        await Parallel.ForEachAsync(claims,
            new ParallelOptions { MaxDegreeOfParallelism = _options.MaxConcurrentDispatches, CancellationToken = cancellationToken },
            async (claim, ct) =>
            {
                await using var scope = await scopeFactory.CreateAsync(persistenceScope, ct);
                if (await FireAsync(persistenceScope, scope.ServiceProvider, lease, claim, now, ct))
                    Interlocked.Increment(ref fired);
            });

        if (fired > 0 && Logger.IsEnabled(LogLevel.Debug))
            Logger.LogDebug("Recurring-trigger sweep fired {Fired}/{DueCount} claimed occurrence(s)", fired, claims.Count);
    }

    // Returns true when the claimed occurrence was accepted. A per-occurrence failure never escapes the sweep; it leaves the
    // occurrence in the cursor to be fired again.
    private async Task<bool> FireAsync(PersistenceScope persistenceScope, IServiceProvider services,
        FencedClaimLease<RecurringTriggerOccurrenceClaim> lease, RecurringTriggerOccurrenceClaim claim, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var store = services.GetRequiredService<IRecurringTriggerScheduleStore>();
        var calculator = services.GetRequiredService<IRecurringScheduleCalculator>();
        var schedule = claim.Schedule;
        var resource = schedule.Resource
            ?? throw new InvalidDataException("A resource recurrence claim returned a workflow-owned occurrence.");
        try
        {
            // An occurrence is not handed over while the schedule could not move past it.
            calculator.ComputeNext(schedule.Kind, schedule.Expression, now, resource.TimeZoneId);
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "Resource schedule '{ScheduleId}' cannot calculate its next firing; its one occurrence is retained for retry", schedule.ScheduleId);
            await ReleaseAsync(store, claim, now, cancellationToken);
            return false;
        }

        var run = await lease.RunRenewingAsync(claim, async ct =>
        {
            await AdmitAsync(persistenceScope, services, claim, resource, ct);
            return true;
        }, cancellationToken);

        switch (run.Status)
        {
            case FencedClaimRunStatus.LostBeforeSideEffect:
            case FencedClaimRunStatus.LostDuringSideEffect:
                LogClaimLost(claim, "renew before admission", run.Exception);
                return false;

            case FencedClaimRunStatus.Faulted:
                Logger.LogError(
                    run.Exception,
                    "Recurring schedule '{ScheduleId}' admission of occurrence {Occurrence} threw; the occurrence is kept and retried after backoff",
                    schedule.ScheduleId,
                    schedule.NextOccurrence);
                await ReleaseAsync(store, run.Claim, now, cancellationToken,
                    run.Exception is StandaloneTriggerAdmissionRefusedException { Code: "no-eligible-subscribers" }
                        ? RecurringTriggerScheduleFailureReason.NoEligibleSubscribers
                        : RecurringTriggerScheduleFailureReason.AdmissionUnavailable);
                return false;
        }

        DateTimeOffset? next;
        try
        {
            var currentTime = _timeProvider.GetUtcNow();
            var afterAccepted = currentTime > schedule.NextOccurrence ? currentTime : schedule.NextOccurrence;
            next = calculator.ComputeNext(schedule.Kind, schedule.Expression, afterAccepted, resource.TimeZoneId)?.ToUniversalTime();
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "Resource schedule '{ScheduleId}' accepted its frozen cohort but cannot advance; retry retains that same source key", schedule.ScheduleId);
            await ReleaseAsync(store, run.Claim, _timeProvider.GetUtcNow(), cancellationToken);
            return false;
        }

        var settled = next is { } occurrence
            ? await store.SettleClaimAsync(run.Claim, occurrence, cancellationToken)
            : await store.ExhaustClaimAsync(run.Claim, cancellationToken);
        if (!settled)
            LogClaimLost(claim, next is null ? "exhaust" : "settle", exception: null);
        return true;
    }

    private static async Task AdmitAsync(PersistenceScope persistenceScope, IServiceProvider services, RecurringTriggerOccurrenceClaim claim,
        RecurringTriggerOwner resource, CancellationToken cancellationToken)
    {
        var sources = services.GetServices<IStandaloneScheduleSource>()
            .Where(source => source.Supports(resource.SourceTypeKey, resource.SourceFamily)).ToArray();
        if (sources.Length != 1)
            throw new NotSupportedException("The resource schedule requires exactly one installed owner for its source family.");
        var accepted = await sources[0].AdmitAsync(persistenceScope, claim, cancellationToken);
        if (accepted.Item.StandaloneIngress is null || accepted.Item.SubscriptionDelivery?.Recipients.Count is not > 0)
            throw new InvalidDataException("A resource occurrence cannot advance without a positive accepted source cohort.");
        StandaloneScheduleAuthority.Validate(claim, accepted.Item.StandaloneIngress);
    }

    private async Task ReleaseAsync(
        IRecurringTriggerScheduleStore store,
        RecurringTriggerOccurrenceClaim claim,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        RecurringTriggerScheduleFailureReason? failureReason = null)
    {
        var delay = ComputeBackoff(_options.SweepInterval, _options.MaxBackoffInterval, checked(claim.FailureCount + 1));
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
}
