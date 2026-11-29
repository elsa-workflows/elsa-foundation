using System.Collections.Concurrent;
using Elsa.Tasks.Schedules;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Resumption.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Runtime.Resumption;

/// <summary>
/// Recurring background pump that drives <see cref="IRuntimeResumptionService"/>. Each tick runs one
/// bounded sweep. Whole-sweep failure backoff comes from <see cref="BackoffSweepWorkerTask"/>; on top of
/// it this pump parks individual executions: an execution whose re-drive faults or is rejected is
/// excluded for a geometrically growing window, so a single poisoned execution cannot occupy a re-drive
/// slot on every tick and starve healthy executions out of the per-sweep cap
/// (<see cref="RuntimeResumptionOptions.MaxExecutionsPerSweep"/>).
/// </summary>
public sealed class RuntimeResumptionPumpTask : BackoffSweepWorkerTask
{
    private static readonly IReadOnlySet<string> EmptyExcluded = new HashSet<string>(StringComparer.Ordinal);

    private static readonly PersistenceScope DirectConstructionScope = new(PersistenceScope.DefaultValue);

    private readonly IPersistenceScopeRunner? _scopeRunner;
    private readonly IRuntimeResumptionService? _resumptionService;
    private readonly IOptions<RuntimeResumptionOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<ExecutionBackoffKey, ExecutionBackoff> _executionBackoff = new();

    [ActivatorUtilitiesConstructor]
    public RuntimeResumptionPumpTask(
        IPersistenceScopeRunner scopeRunner,
        IOptions<RuntimeResumptionOptions> options,
        TimeProvider timeProvider,
        ILogger<RuntimeResumptionPumpTask> logger)
        : this(options, timeProvider, logger)
    {
        ArgumentNullException.ThrowIfNull(scopeRunner);
        _scopeRunner = scopeRunner;
    }

    /// <summary>Direct-construction seam retained for focused pump tests and custom hosts.</summary>
    public RuntimeResumptionPumpTask(
        IRuntimeResumptionService resumptionService,
        IOptions<RuntimeResumptionOptions> options,
        TimeProvider timeProvider,
        ILogger<RuntimeResumptionPumpTask> logger)
        : this(options, timeProvider, logger)
    {
        ArgumentNullException.ThrowIfNull(resumptionService);

        _resumptionService = resumptionService;
    }

    private RuntimeResumptionPumpTask(
        IOptions<RuntimeResumptionOptions> options,
        TimeProvider timeProvider,
        ILogger<RuntimeResumptionPumpTask> logger)
        : base(logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _options = options;
        _timeProvider = timeProvider;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_options.Value.MaxConcurrentDispatches);
    }

    protected override TimeSpan SweepInterval => _options.Value.SweepInterval;

    protected override TimeSpan MaxBackoffInterval => _options.Value.MaxBackoffInterval;

    protected override async Task SweepAsync(CancellationToken cancellationToken)
    {
        var options = _options.Value;
        var now = _timeProvider.GetUtcNow();

        if (_scopeRunner is null)
        {
            await SweepAsync(DirectConstructionScope, _resumptionService!, options, now, cancellationToken);
        }
        else
        {
            await _scopeRunner.RunAsync(async (persistenceScope, operationScope, operationCancellationToken) =>
            {
                await CleanTestScopesAsync(persistenceScope, operationScope, now, operationCancellationToken);
                await SweepAsync(
                    persistenceScope,
                    operationScope.ServiceProvider.GetRequiredService<IRuntimeResumptionService>(),
                    options,
                    now,
                    operationCancellationToken);
            }, cancellationToken);
        }
    }

    protected override void OnSweepFailed(Exception exception, int consecutiveFailures, TimeSpan backoffInterval)
    {
        if (exception is OutboxProcessingException outboxException)
        {
            Logger.LogError(
                new EventId(68107, "RuntimePostCommitResultRecordingFailed"),
                "Runtime resumption sweep could not record a post-commit delivery result. OutboxItemId={OutboxItemId} IntentId={IntentId} ConsecutiveFailures={ConsecutiveFailures} BackoffInterval={BackoffInterval}",
                outboxException.OutboxItemId,
                outboxException.IntentId,
                consecutiveFailures,
                backoffInterval);
            return;
        }

        Logger.LogError(
            exception,
            "Runtime resumption sweep failed ({ConsecutiveFailures} consecutive); backing off to {Interval}",
            consecutiveFailures,
            backoffInterval);
    }

    // Test-scope cleanup rides on the resumption tick but must never cost it (#2195): a cleanup race or a persistently
    // unreadable scope row would otherwise abort every sweep, so no outbox item is delivered and no execution re-driven
    // while it lasts. Cleanup runs in an operation scope of its own, so a failure cannot leave half-written tracked state
    // in the context the resumption sweep then saves through, and its failure is logged rather than thrown. Cancellation
    // still propagates: shutdown is not a cleanup failure.
    private async ValueTask CleanTestScopesAsync(
        PersistenceScope persistenceScope,
        PersistenceOperationScope operationScope,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (operationScope.ServiceProvider.GetService<IWorkflowTestScopeCleaner>() is null)
            return;

        try
        {
            await using var cleanupScope = await operationScope.ServiceProvider
                .GetRequiredService<IPersistenceOperationScopeFactory>()
                .CreateAsync(persistenceScope, cancellationToken);
            await cleanupScope.ServiceProvider.GetRequiredService<IWorkflowTestScopeCleaner>().SweepAsync(now, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Logger.LogError(
                new EventId(68114, "WorkflowTestScopeCleanupFailed"),
                exception,
                "Workflow test-scope cleanup failed in persistence scope {PersistenceScope}; the resumption sweep continues and cleanup is retried on the next tick",
                persistenceScope.Value);
        }
    }

    private async ValueTask SweepAsync(
        PersistenceScope persistenceScope,
        IRuntimeResumptionService resumptionService,
        RuntimeResumptionOptions options,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var request = new RuntimeResumptionSweepRequest(
            outboxBatchSize: options.OutboxBatchSize,
            backlogBatchSize: options.BacklogBatchSize,
            recoveryScanBatchSize: options.RecoveryScanBatchSize,
            leaseTimeout: options.LeaseTimeout,
            heartbeatTimeout: options.HeartbeatTimeout,
            maxExecutionsPerSweep: options.MaxExecutionsPerSweep,
            excludedWorkflowExecutionIds: SnapshotExcluded(persistenceScope, options, now))
        {
            MaxConcurrentDispatches = options.MaxConcurrentDispatches,
            // The pump never runs a re-driven drain inside its sweep (#6232): sweeps are serial, so a long one (a bulk
            // dispatch root's) stopped every later outbox step, and no child start was delivered until it ended. The
            // turn's own outcome feeds the same per-execution backoff when it ends.
            DetachedRedriveCompleted = dispatch =>
                ApplyExecutionBackoff(new ExecutionBackoffKey(persistenceScope, dispatch.WorkflowExecutionId), dispatch, options, _timeProvider.GetUtcNow())
        };
        var result = await resumptionService.SweepAsync(request, cancellationToken);

        ApplyPerExecutionBackoff(persistenceScope, result, options, now);
        if (result.DidWork && Logger.IsEnabled(LogLevel.Debug))
            Logger.LogDebug(
                "Resumption sweep delivered {Delivered}/{Attempted} outbox items, re-drove {Dispatches} execution(s), and purged {PurgedItems} residual work item(s) from {PurgedExecutions} terminal execution(s)",
                result.OutboxDeliveredCount,
                result.OutboxAttemptedCount,
                result.Dispatches.Count,
                result.PurgedWorkItemCount,
                result.TerminalExecutionsPurged);
    }

    private IReadOnlySet<string> SnapshotExcluded(
        PersistenceScope persistenceScope,
        RuntimeResumptionOptions options,
        DateTimeOffset now)
    {
        HashSet<string>? excluded = null;
        var pruneBefore = now - options.MaxBackoffInterval;

        foreach (var pair in _executionBackoff)
        {
            if (pair.Key.PersistenceScope == persistenceScope && pair.Value.NextEligibleAt > now)
                (excluded ??= new HashSet<string>(StringComparer.Ordinal)).Add(pair.Key.WorkflowExecutionId);
            else if (pair.Value.NextEligibleAt <= pruneBefore)
                // Eligible for a full max-backoff window without reappearing: the execution is gone, drop it so the map stays bounded.
                _executionBackoff.TryRemove(pair.Key, out _);
        }

        return excluded ?? EmptyExcluded;
    }

    private void ApplyPerExecutionBackoff(
        PersistenceScope persistenceScope,
        RuntimeResumptionSweepResult result,
        RuntimeResumptionOptions options,
        DateTimeOffset now)
    {
        // A detached re-drive's admission says nothing about its turn, whose outcome arrives through
        // DetachedRedriveCompleted, possibly before this sweep returns. A deferral re-drove nothing, so it says nothing
        // either: a later sweep deferred because the faulting turn still held the mailbox would otherwise erase the
        // backoff that turn's outcome set. Clearing the backoff on either could undo an outcome that counts.
        foreach (var dispatch in result.Dispatches.Where(dispatch => !dispatch.Detached && dispatch.Outcome != RuntimeResumptionDispatchOutcome.Deferred))
            ApplyExecutionBackoff(new ExecutionBackoffKey(persistenceScope, dispatch.WorkflowExecutionId), dispatch, options, now);
    }

    // Also called from a detached turn's thread, so every update is one atomic dictionary operation.
    private void ApplyExecutionBackoff(
        ExecutionBackoffKey key,
        RuntimeResumptionDispatch dispatch,
        RuntimeResumptionOptions options,
        DateTimeOffset now)
    {
        if (dispatch.Outcome is RuntimeResumptionDispatchOutcome.Faulted or RuntimeResumptionDispatchOutcome.Rejected)
        {
            _executionBackoff.AddOrUpdate(
                key,
                static (_, state) => Backoff(1, state.Options, state.Now),
                static (_, current, state) => Backoff(current.Failures + 1, state.Options, state.Now),
                (Options: options, Now: now));
        }
        else
        {
            _executionBackoff.TryRemove(key, out _);
        }
    }

    private static ExecutionBackoff Backoff(int failures, RuntimeResumptionOptions options, DateTimeOffset now) =>
        new(now + ComputeBackoff(options.SweepInterval, options.MaxBackoffInterval, failures), failures);

    private readonly record struct ExecutionBackoffKey(PersistenceScope PersistenceScope, string WorkflowExecutionId);

    private readonly record struct ExecutionBackoff(DateTimeOffset NextEligibleAt, int Failures);
}
