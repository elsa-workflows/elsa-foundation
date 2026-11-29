using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executions;
using Elsa.Workflows.Runtime.Services.Recovery;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed partial class RuntimeResumptionServiceTests
{
    private static readonly TimeSpan SweepDeadline = TimeSpan.FromSeconds(30);

    /// <summary>
    /// #6232: a bulk dispatch root drains inside its start call and holds its in-process mailbox for minutes, while its
    /// queued scheduler work makes it a backlog candidate. The sweep re-drove it and waited on that mailbox. The pump is
    /// serial, so no later sweep ran: the outbox step that starts the children never ran again, and the undelivered child
    /// starts stayed pending and claimable with no error. The re-drive now answers Deferred while the mailbox runs another
    /// turn, the sweep finishes and re-drives the others, and once the turn ends the execution is re-driven as usual.
    /// </summary>
    [Fact]
    public async Task SweepAsync_DoesNotWaitBehindAMailboxThatIsRunningAnotherTurn()
    {
        var executor = new MailboxHoldingExecutor("wfexec-root");
        var agents = new InProcessWorkflowExecutionActorProvider(executor);
        var outbox = new FakeOutboxProcessor();
        var service = new RuntimeResumptionService(
            outbox,
            await QueueWithBacklogAsync("wfexec-root", "wfexec-other"),
            new FakeRecoveryScanner(),
            agents,
            new ShortRuntimeExecutionIdGenerator(),
            new FakeTimeProvider(Now),
            new InMemoryWorkflowExecutionStateStore(),
            OpenPauseGate(),
            new RuntimeResumptionDiscoveryStateStore(),
            new InMemoryExecutionLivenessStateStore());

        // The root's start call holds its mailbox for as long as its drain runs.
        var rootAgent = await agents.GetAgentAsync(Activation("wfexec-root"));
        var rootStart = rootAgent.EnqueueAsync(Envelope("wfexec-root", "start")).AsTask();
        await executor.Holding;

        var first = await service.SweepAsync(new RuntimeResumptionSweepRequest()).AsTask().WaitAsync(SweepDeadline);
        var second = await service.SweepAsync(new RuntimeResumptionSweepRequest()).AsTask().WaitAsync(SweepDeadline);

        // Both sweeps ran their outbox step: the next batch of child starts is not stranded behind the root.
        Assert.Equal(2, outbox.Requests.Count);
        foreach (var sweep in new[] { first, second })
        {
            Assert.Equal(
                [("wfexec-other", RuntimeResumptionDispatchOutcome.Accepted), ("wfexec-root", RuntimeResumptionDispatchOutcome.Deferred)],
                sweep.Dispatches.Select(dispatch => (dispatch.WorkflowExecutionId, dispatch.Outcome)).Order());
        }
        Assert.Equal(["start"], executor.Processed.Where(envelope => envelope.WorkflowExecutionId == "wfexec-root").Select(envelope => envelope.EnvelopeId));

        // The turn ends; the deferred re-drives consumed no key, so the next sweep's re-drive runs.
        executor.Release();
        await rootStart.WaitAsync(SweepDeadline);
        var afterRelease = await service.SweepAsync(new RuntimeResumptionSweepRequest()).AsTask().WaitAsync(SweepDeadline);

        Assert.Contains(afterRelease.Dispatches, dispatch =>
            dispatch.WorkflowExecutionId == "wfexec-root" && dispatch.Outcome == RuntimeResumptionDispatchOutcome.Accepted);
        Assert.Equal(2, executor.Processed.Count(envelope => envelope.WorkflowExecutionId == "wfexec-root"));
    }

    /// <summary>
    /// A live execution lease alone does not hold a re-drive back (#6232): a departed host's reclaimed execution keeps
    /// its unexpired lease, and the sweep must re-drive it at once. Only a mailbox running another turn defers.
    /// </summary>
    [Fact]
    public async Task SweepAsync_RedrivesAnExecutionWithALiveLeaseWhoseMailboxIsFree()
    {
        var harness = new Harness(workQueue: await QueueWithBacklogAsync("wfexec-reclaimed"));
        await new RuntimeExecutionOwnershipService(
                harness.Liveness,
                new FakeTimeProvider(Now),
                new RuntimeExecutionOwnershipOptions { OwnerId = "owner-departed", LeaseDuration = TimeSpan.FromMinutes(5) })
            .AcquireAsync("wfexec-reclaimed");

        var result = await harness.Service.SweepAsync(new RuntimeResumptionSweepRequest());

        var dispatch = Assert.Single(result.Dispatches);
        Assert.Equal(("wfexec-reclaimed", RuntimeResumptionDispatchOutcome.Accepted), (dispatch.WorkflowExecutionId, dispatch.Outcome));
    }

    /// <summary>A caller that may wait still queues behind the running turn, unchanged (#6232).</summary>
    [Fact]
    public async Task EnqueueAsync_WaitsForTheRunningTurnUnlessAskedToDefer()
    {
        var executor = new MailboxHoldingExecutor("wfexec-held");
        var agent = await new InProcessWorkflowExecutionActorProvider(executor).GetAgentAsync(Activation("wfexec-held"));
        var running = agent.EnqueueAsync(Envelope("wfexec-held", "first")).AsTask();
        await executor.Holding;

        var deferred = await agent.EnqueueAsync(Envelope("wfexec-held", "deferred"), new WorkflowExecutionCommandDispatchOptions { DeferWhenBusy = true });
        var waiting = agent.EnqueueAsync(Envelope("wfexec-held", "waiting")).AsTask();

        Assert.Equal(WorkflowExecutionCommandDispatchStatus.Deferred, deferred.Status);
        Assert.False(waiting.IsCompleted);
        executor.Release();
        Assert.Equal(WorkflowExecutionCommandDispatchStatus.Accepted, (await waiting.WaitAsync(SweepDeadline)).Status);
        await running.WaitAsync(SweepDeadline);
        Assert.Equal(["first", "waiting"], executor.Processed.Select(envelope => envelope.EnvelopeId));
    }

    private static WorkflowExecutionActorActivationRequest Activation(string workflowExecutionId) =>
        new(
            workflowExecutionId: workflowExecutionId,
            reason: WorkflowExecutionActorActivationReason.Recovery,
            requestedAt: Now,
            requestedBy: "test",
            requiredCapabilities: WorkflowExecutionActorCapabilities.InProcessMailbox,
            partition: new WorkflowExecutionPartition(WorkflowExecutionPartition.DefaultValue));

    private static WorkflowExecutionCommandEnvelope Envelope(string workflowExecutionId, string envelopeId)
    {
        var metadata = new Dictionary<string, string>();
        return new WorkflowExecutionCommandEnvelope(
            envelopeId: envelopeId,
            workflowExecutionId: workflowExecutionId,
            command: new WorkflowExecutionCommand($"command-{envelopeId}", workflowExecutionId, WorkflowExecutionCommandKind.RunSchedulerWork, Now, null, metadata),
            idempotencyKey: $"{workflowExecutionId}:{envelopeId}",
            deliveryMode: WorkflowExecutionCommandDeliveryMode.AtLeastOnce,
            enqueuedAt: Now,
            metadata: metadata,
            partition: new WorkflowExecutionPartition(WorkflowExecutionPartition.DefaultValue));
    }

    /// <summary>Holds the mailbox turn of one execution's first command until released, as a long drain does.</summary>
    private sealed class MailboxHoldingExecutor(string heldWorkflowExecutionId) : IWorkflowExecutionCommandExecutor
    {
        private readonly TaskCompletionSource _holding = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<WorkflowExecutionCommandEnvelope> _processed = [];
        private int _held;

        public Task Holding => _holding.Task;

        public IReadOnlyList<WorkflowExecutionCommandEnvelope> Processed
        {
            get { lock (_processed) return _processed.ToArray(); }
        }

        public void Release() => _released.TrySetResult();

        public async ValueTask<WorkflowExecutionCommandProcessResult> ProcessAsync(WorkflowExecutionCommandEnvelope envelope, CancellationToken cancellationToken = default)
        {
            lock (_processed) _processed.Add(envelope);
            if (envelope.WorkflowExecutionId == heldWorkflowExecutionId && Interlocked.Exchange(ref _held, 1) == 0)
            {
                _holding.TrySetResult();
                await _released.Task.WaitAsync(cancellationToken);
            }

            return WorkflowExecutionCommandProcessResult.NoDrain;
        }
    }
}
