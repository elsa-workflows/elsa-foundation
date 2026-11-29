using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Resumption;
using Elsa.Workflows.Runtime.Resumption.Options;
using Elsa.Workflows.Runtime.Services.Executions;
using Elsa.Workflows.Runtime.Services.Recovery;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed partial class RuntimeResumptionServiceTests
{
    /// <summary>
    /// #6232, as it still happened after the busy-mailbox deferral: a bulk dispatch root's start call gave up (its HTTP
    /// client timed out, which cancels the drain), so its remaining dispatch work was queued and the next sweep re-drove
    /// it. The mailbox was free, so the sweep ran the root's whole remaining drain itself, for minutes. Sweeps are serial:
    /// no later outbox step ran, and none of the child starts the root kept recording was delivered until it ended.
    /// The pump now hands a re-driven turn off once the mailbox admits it, so the child starts queued while the root's
    /// re-driven drain runs are all delivered before that drain ends.
    /// </summary>
    [Fact]
    public async Task Pump_DeliversChildStartsQueuedWhileARedrivenRootDrainHoldsItsMailbox()
    {
        const int childStarts = 30;
        var executor = new HeldDrainExecutor("wfexec-root");
        var outbox = new ChildStartOutbox(childStarts);
        var service = NewDetachingService(executor, outbox, await QueueWithBacklogAsync("wfexec-root"));
        var pump = NewPump(service, new RuntimeResumptionOptions { OutboxBatchSize = 10 });

        // The first sweep re-drives the root, whose drain now runs, and holds its mailbox, until released.
        await pump.ExecuteAsync(CancellationToken.None).WaitAsync(SweepDeadline);
        await executor.Holding;

        // Later sweeps keep running their outbox step while that drain runs.
        while (outbox.Pending > 0)
            await pump.ExecuteAsync(CancellationToken.None).WaitAsync(SweepDeadline);

        Assert.Equal(childStarts, outbox.Delivered);
        Assert.False(executor.Released);
        Assert.Equal(["runtime-resumption"], executor.Turns);
        // While its drain runs, the root's later re-drives are deferred, not queued behind it.
        Assert.All(service.Results.Skip(1), result => Assert.Equal(
            (RuntimeResumptionDispatchOutcome.Deferred, RuntimeResumptionService.MailboxBusyFailure),
            (Assert.Single(result.Dispatches).Outcome, result.Dispatches.Single().Failure)));

        executor.Release(WorkflowExecutionCommandProcessResult.NoDrain);
        await executor.Finished.WaitAsync(SweepDeadline);
    }

    /// <summary>
    /// The sweep reports a re-drive the mailbox admitted as accepted and detached at once, and the turn's own outcome
    /// later, through the request's callback. Without the callback it still waits for the turn, as direct callers expect.
    /// </summary>
    [Fact]
    public async Task SweepAsync_ReportsADetachedRedriveAtAdmissionAndItsTurnsOutcomeWhenItEnds()
    {
        var executor = new HeldDrainExecutor("wfexec-root");
        var service = NewDetachingService(executor, new ChildStartOutbox(0), await QueueWithBacklogAsync("wfexec-root"));
        var completed = new TaskCompletionSource<RuntimeResumptionDispatch>(TaskCreationOptions.RunContinuationsAsynchronously);

        var sweep = await service.SweepAsync(new RuntimeResumptionSweepRequest { DetachedRedriveCompleted = dispatch => completed.TrySetResult(dispatch) })
            .AsTask().WaitAsync(SweepDeadline);

        var admitted = Assert.Single(sweep.Dispatches);
        Assert.Equal(("wfexec-root", RuntimeResumptionDispatchOutcome.Accepted, true), (admitted.WorkflowExecutionId, admitted.Outcome, admitted.Detached));
        Assert.False(completed.Task.IsCompleted);

        executor.Release(new WorkflowExecutionCommandProcessResult(true, RuntimeSchedulerDrainStopReason.Faulted, true, false, "boom"));
        var turn = await completed.Task.WaitAsync(SweepDeadline);

        Assert.Equal(("wfexec-root", RuntimeResumptionDispatchOutcome.Rejected, admitted.EnvelopeId, false),
            (turn.WorkflowExecutionId, turn.Outcome, turn.EnvelopeId, turn.Detached));
    }

    /// <summary>
    /// A detached turn's fault feeds the pump's per-execution backoff, as a fault the sweep waited for did, and its own
    /// admission does not clear that backoff again: the poisoned execution is skipped on the next sweep.
    /// </summary>
    [Fact]
    public async Task Pump_BacksOffAnExecutionWhoseDetachedTurnFaulted()
    {
        var executor = new HeldDrainExecutor("wfexec-root");
        var service = NewDetachingService(executor, new ChildStartOutbox(0), await QueueWithBacklogAsync("wfexec-root"));
        var pump = NewPump(service, new RuntimeResumptionOptions());

        await pump.ExecuteAsync(CancellationToken.None).WaitAsync(SweepDeadline);
        executor.Release(new WorkflowExecutionCommandProcessResult(true, RuntimeSchedulerDrainStopReason.Faulted, true, false, "boom"));
        await executor.Finished.WaitAsync(SweepDeadline);
        await service.WaitForDetachedOutcomesAsync(1).WaitAsync(SweepDeadline);

        await pump.ExecuteAsync(CancellationToken.None).WaitAsync(SweepDeadline);

        Assert.Contains("wfexec-root", service.Requests[1].ExcludedWorkflowExecutionIds);
        Assert.Empty(service.Results[1].Dispatches);
    }

    /// <summary>
    /// The in-process mailbox answers a detaching caller once the command is admitted; the turn runs on and its own
    /// result goes to the callback. A command answered before admission (here a busy mailbox) is answered as usual and
    /// reports nothing later.
    /// </summary>
    [Fact]
    public async Task InProcessMailbox_AnswersADetachingCallerAtAdmissionAndReportsTheTurnWhenItEnds()
    {
        var executor = new HeldDrainExecutor("wfexec-root");
        var agent = await new InProcessWorkflowExecutionActorProvider(executor).GetAgentAsync(Activation("wfexec-root"));
        var outcomes = new List<WorkflowExecutionCommandDispatchResult>();
        var reported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new WorkflowExecutionCommandDispatchOptions
        {
            DeferWhenBusy = true,
            DetachAfterAdmission = true,
            DetachedTurnCompleted = result =>
            {
                lock (outcomes) outcomes.Add(result);
                reported.TrySetResult();
            }
        };

        var admitted = await agent.EnqueueAsync(Envelope("wfexec-root", "redrive"), options).AsTask().WaitAsync(SweepDeadline);
        var busy = await agent.EnqueueAsync(Envelope("wfexec-root", "second"), options).AsTask().WaitAsync(SweepDeadline);

        Assert.Equal(WorkflowExecutionCommandDispatchStatus.Accepted, admitted.Status);
        Assert.Equal("true", admitted.Metadata[RuntimeMetadataKeys.DispatchDetached]);
        Assert.Equal(WorkflowExecutionCommandDispatchStatus.Deferred, busy.Status);
        Assert.Equal("true", busy.Metadata[RuntimeMetadataKeys.DispatchMailboxBusy]);

        executor.Release(WorkflowExecutionCommandProcessResult.NoDrain);
        await reported.Task.WaitAsync(SweepDeadline);

        var outcome = Assert.Single(outcomes);
        Assert.Equal(("redrive", WorkflowExecutionCommandDispatchStatus.Accepted), (outcome.EnvelopeId, outcome.Status));
        Assert.False(outcome.Metadata.ContainsKey(RuntimeMetadataKeys.DispatchDetached));
    }

    /// <summary>
    /// A later sweep deferred because the faulting turn still held the mailbox re-drove nothing, so it must not erase
    /// the backoff that turn's outcome set, even when that outcome lands before the deferring sweep returns.
    /// </summary>
    [Fact]
    public async Task Pump_KeepsADetachedTurnsBackoffWhenALaterSweepWasDeferredBehindIt()
    {
        var executor = new HeldDrainExecutor("wfexec-root");
        var service = NewDetachingService(executor, new ChildStartOutbox(0), await QueueWithBacklogAsync("wfexec-root"));
        var pump = NewPump(service, new RuntimeResumptionOptions());

        await pump.ExecuteAsync(CancellationToken.None).WaitAsync(SweepDeadline);
        service.AfterSweep = async () =>
        {
            service.AfterSweep = null;
            executor.Release(new WorkflowExecutionCommandProcessResult(true, RuntimeSchedulerDrainStopReason.Faulted, true, false, "boom"));
            await service.WaitForDetachedOutcomesAsync(1).WaitAsync(SweepDeadline);
        };
        await pump.ExecuteAsync(CancellationToken.None).WaitAsync(SweepDeadline);
        await pump.ExecuteAsync(CancellationToken.None).WaitAsync(SweepDeadline);

        Assert.Equal(RuntimeResumptionDispatchOutcome.Deferred, Assert.Single(service.Results[1].Dispatches).Outcome);
        Assert.Contains("wfexec-root", service.Requests[2].ExcludedWorkflowExecutionIds);
    }

    /// <summary>
    /// The caller's load charge cannot follow a detached turn, so the turn carries one of its own for as long as it runs:
    /// a re-driven drain of minutes still weighs on admission.
    /// </summary>
    [Fact]
    public async Task InProcessMailbox_ChargesADetachedTurnToTheAdmissionLoadUntilItEnds()
    {
        var executor = new HeldDrainExecutor("wfexec-root");
        var load = new Elsa.Workflows.Runtime.Services.Scheduler.DispatchRuntimeAdmissionLoadSignal();
        var agent = await new InProcessWorkflowExecutionActorProvider(executor) { LoadSignal = load }.GetAgentAsync(Activation("wfexec-root"));
        var reported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await agent.EnqueueAsync(Envelope("wfexec-root", "redrive"), DetachingOptions(_ => reported.TrySetResult())).AsTask().WaitAsync(SweepDeadline);
        await executor.Holding;

        Assert.False(load.HasAmbientCharge);
        Assert.Equal(1, load.InFlightDispatches);

        executor.Release(WorkflowExecutionCommandProcessResult.NoDrain);
        await reported.Task.WaitAsync(SweepDeadline);
        Assert.Equal(0, load.InFlightDispatches);
    }

    /// <summary>A detached turn that throws is reported as accepted but faulted, carrying the failure.</summary>
    [Fact]
    public async Task InProcessMailbox_ReportsADetachedTurnThatThrowsAsFaulted()
    {
        var executor = new HeldDrainExecutor("wfexec-root");
        var agent = await new InProcessWorkflowExecutionActorProvider(executor).GetAgentAsync(Activation("wfexec-root"));
        var reported = new TaskCompletionSource<WorkflowExecutionCommandDispatchResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        await agent.EnqueueAsync(Envelope("wfexec-root", "redrive"), DetachingOptions(result => reported.TrySetResult(result))).AsTask().WaitAsync(SweepDeadline);
        executor.Fail(new InvalidOperationException("store gone"));
        var outcome = await reported.Task.WaitAsync(SweepDeadline);

        Assert.Equal(("redrive", WorkflowExecutionCommandDispatchStatus.AcceptedButFaulted, "store gone"), (outcome.EnvelopeId, outcome.Status, outcome.Reason));
    }

    /// <summary>
    /// A provider that shuts down under a detached turn cancels it and reports nothing: the resumption sweep re-drives
    /// the queued work on the next start.
    /// </summary>
    [Fact]
    public async Task InProcessMailbox_ReportsNothingForADetachedTurnTheProviderShutsDownUnder()
    {
        var executor = new HeldDrainExecutor("wfexec-root");
        var provider = new InProcessWorkflowExecutionActorProvider(executor);
        var agent = await provider.GetAgentAsync(Activation("wfexec-root"));
        var reported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await agent.EnqueueAsync(Envelope("wfexec-root", "redrive"), DetachingOptions(_ => reported.TrySetResult())).AsTask().WaitAsync(SweepDeadline);
        await executor.Holding;
        provider.Dispose();
        await executor.Finished.WaitAsync(SweepDeadline);

        Assert.True(executor.Cancelled);
        Assert.NotSame(reported.Task, await Task.WhenAny(reported.Task, Task.Delay(TimeSpan.FromMilliseconds(500))));
    }

    /// <summary>A detaching caller that gives up before its command is admitted admits nothing and is reported nothing.</summary>
    [Fact]
    public async Task InProcessMailbox_AdmitsNothingForADetachingCallerCancelledBeforeAdmission()
    {
        var executor = new HeldDrainExecutor("wfexec-not-held");
        var agent = await new InProcessWorkflowExecutionActorProvider(executor).GetAgentAsync(Activation("wfexec-root"));
        var reports = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            agent.EnqueueAsync(Envelope("wfexec-root", "redrive"), DetachingOptions(_ => Interlocked.Increment(ref reports)), new CancellationToken(canceled: true)).AsTask());
        var admitted = await agent.EnqueueAsync(Envelope("wfexec-root", "redrive"), new WorkflowExecutionCommandDispatchOptions { DeferWhenBusy = true })
            .AsTask().WaitAsync(SweepDeadline);

        // The key was not consumed and nothing ran: the same envelope is admitted afterwards, as the first turn.
        Assert.Equal(WorkflowExecutionCommandDispatchStatus.Accepted, admitted.Status);
        Assert.Equal(["redrive"], executor.Turns);
        Assert.Equal(0, reports);
    }

    private static WorkflowExecutionCommandDispatchOptions DetachingOptions(Action<WorkflowExecutionCommandDispatchResult> completed) =>
        new() { DeferWhenBusy = true, DetachAfterAdmission = true, DetachedTurnCompleted = completed };

    private static RecordingResumptionService NewDetachingService(
        IWorkflowExecutionCommandExecutor executor,
        IRuntimePostCommitOutboxProcessor outbox,
        IWorkflowSchedulerWorkQueue queue) =>
        new(new RuntimeResumptionService(
            outbox,
            queue,
            new FakeRecoveryScanner(),
            new InProcessWorkflowExecutionActorProvider(executor),
            new ShortRuntimeExecutionIdGenerator(),
            new FakeTimeProvider(Now),
            new InMemoryWorkflowExecutionStateStore(),
            OpenPauseGate(),
            new RuntimeResumptionDiscoveryStateStore(),
            new InMemoryExecutionLivenessStateStore()));

    private static RuntimeResumptionPumpTask NewPump(IRuntimeResumptionService service, RuntimeResumptionOptions options) =>
        new(service, Options.Create(options), new FakeTimeProvider(Now), NullLogger<RuntimeResumptionPumpTask>.Instance);

    /// <summary>Records each sweep's request and result, and counts the detached outcomes reported back to the caller.</summary>
    private sealed class RecordingResumptionService(IRuntimeResumptionService inner) : IRuntimeResumptionService
    {
        private readonly List<RuntimeResumptionSweepRequest> _requests = [];
        private readonly List<RuntimeResumptionSweepResult> _results = [];
        private readonly SemaphoreSlim _detachedOutcomes = new(0);

        /// <summary>Runs after the inner sweep, before the pump sees its result.</summary>
        public Func<Task>? AfterSweep { get; set; }

        public IReadOnlyList<RuntimeResumptionSweepRequest> Requests
        {
            get { lock (_requests) return _requests.ToArray(); }
        }

        public IReadOnlyList<RuntimeResumptionSweepResult> Results
        {
            get { lock (_results) return _results.ToArray(); }
        }

        public async Task WaitForDetachedOutcomesAsync(int count)
        {
            for (var index = 0; index < count; index++)
                await _detachedOutcomes.WaitAsync();
        }

        public async ValueTask<RuntimeResumptionSweepResult> SweepAsync(RuntimeResumptionSweepRequest request, CancellationToken cancellationToken = default)
        {
            lock (_requests) _requests.Add(request);
            var callback = request.DetachedRedriveCompleted;
            var observed = new RuntimeResumptionSweepRequest(
                request.OutboxBatchSize,
                request.BacklogBatchSize,
                request.RecoveryScanBatchSize,
                request.LeaseTimeout,
                request.HeartbeatTimeout,
                request.MaxExecutionsPerSweep,
                request.ExcludedWorkflowExecutionIds)
            {
                MaxConcurrentDispatches = request.MaxConcurrentDispatches,
                DetachedRedriveCompleted = callback is null ? null : dispatch =>
                {
                    callback(dispatch);
                    _detachedOutcomes.Release();
                }
            };
            var result = await inner.SweepAsync(observed, cancellationToken);
            if (AfterSweep is { } afterSweep)
                await afterSweep();
            lock (_results) _results.Add(result);
            return result;
        }
    }

    /// <summary>A system-wide outbox holding child starts, delivering up to the batch limit per sweep.</summary>
    private sealed class ChildStartOutbox(int childStarts) : IRuntimePostCommitOutboxProcessor
    {
        private int _pending = childStarts;
        private int _delivered;

        public int Pending => Volatile.Read(ref _pending);
        public int Delivered => Volatile.Read(ref _delivered);

        public ValueTask<RuntimePostCommitOutboxProcessResult> ProcessAsync(RuntimePostCommitOutboxProcessRequest request, CancellationToken cancellationToken = default)
        {
            var batch = Math.Min(request.Limit, _pending);
            var items = Enumerable.Range(_delivered, batch)
                .Select(index => new RuntimePostCommitOutboxProcessedItem($"start-child-{index}", $"intent-{index}", RuntimePostCommitOutboxStatus.Delivered, FailureMessage: null))
                .ToArray();
            _pending -= batch;
            _delivered += batch;
            return new(new RuntimePostCommitOutboxProcessResult(items));
        }
    }

    /// <summary>Holds the first turn of one execution, as a long drain does, until released with the drain's result.</summary>
    private sealed class HeldDrainExecutor(string heldWorkflowExecutionId) : IWorkflowExecutionCommandExecutor
    {
        private readonly TaskCompletionSource _holding = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<WorkflowExecutionCommandProcessResult> _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<string> _turns = [];
        private int _held;

        public Task Holding => _holding.Task;
        public Task Finished => _finished.Task;
        public bool Released => _released.Task.IsCompleted;

        public IReadOnlyList<string> Turns
        {
            get { lock (_turns) return _turns.ToArray(); }
        }

        public bool Cancelled { get; private set; }

        public void Release(WorkflowExecutionCommandProcessResult result) => _released.TrySetResult(result);

        public void Fail(Exception exception) => _released.TrySetException(exception);

        public async ValueTask<WorkflowExecutionCommandProcessResult> ProcessAsync(WorkflowExecutionCommandEnvelope envelope, CancellationToken cancellationToken = default)
        {
            lock (_turns) _turns.Add(envelope.Metadata.TryGetValue("source", out var source) ? source : envelope.EnvelopeId);
            if (envelope.WorkflowExecutionId != heldWorkflowExecutionId || Interlocked.Exchange(ref _held, 1) != 0)
                return WorkflowExecutionCommandProcessResult.NoDrain;

            _holding.TrySetResult();
            try
            {
                return await _released.Task.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                Cancelled = true;
                throw;
            }
            finally
            {
                _finished.TrySetResult();
            }
        }
    }
}
