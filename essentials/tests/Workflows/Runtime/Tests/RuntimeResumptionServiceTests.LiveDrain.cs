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
    /// #6232: a bulk dispatch root drains inside its start call, holding its in-process mailbox for minutes, while its
    /// queued scheduler work makes it a backlog candidate. The sweep re-drove it and waited on that mailbox, and the pump
    /// is serial, so no later sweep ran: the outbox step that starts the children never ran again, and the undelivered
    /// child starts stayed pending and claimable with no error. A live drain owns its own queue, so the sweep now leaves
    /// that execution alone, re-drives the others and finishes; once the drain releases its lease it is re-driven.
    /// </summary>
    [Fact]
    public async Task SweepAsync_DoesNotWaitBehindTheMailboxOfAnExecutionALiveDrainOwns()
    {
        var executor = new MailboxHoldingExecutor("wfexec-root");
        var agents = new InProcessWorkflowExecutionActorProvider(executor);
        var outbox = new FakeOutboxProcessor();
        var liveness = new InMemoryExecutionLivenessStateStore();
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
            liveness);
        var ownership = new RuntimeExecutionOwnershipService(
            liveness,
            new FakeTimeProvider(Now),
            new RuntimeExecutionOwnershipOptions { OwnerId = "owner-root-drain", LeaseDuration = TimeSpan.FromMinutes(1) });

        // The root's start call: it owns the execution and holds its mailbox for as long as its drain runs.
        var lease = await ownership.AcquireAsync("wfexec-root");
        var rootAgent = await agents.GetAgentAsync(Activation("wfexec-root"));
        var rootStart = rootAgent.EnqueueAsync(Envelope("wfexec-root", "start")).AsTask();
        await executor.Holding;

        var first = await service.SweepAsync(new RuntimeResumptionSweepRequest()).AsTask().WaitAsync(SweepDeadline);
        var second = await service.SweepAsync(new RuntimeResumptionSweepRequest()).AsTask().WaitAsync(SweepDeadline);

        // Both sweeps ran their outbox step: the next batch of child starts is not stranded behind the root.
        Assert.Equal(2, outbox.Requests.Count);
        Assert.Equal(["wfexec-other"], first.Dispatches.Select(dispatch => dispatch.WorkflowExecutionId));
        Assert.Equal(["wfexec-other"], second.Dispatches.Select(dispatch => dispatch.WorkflowExecutionId));
        Assert.DoesNotContain(executor.Processed, envelope => envelope.WorkflowExecutionId == "wfexec-root" && envelope.EnvelopeId != "start");

        // The drain ends and releases its lease; its execution is re-driven like any other.
        executor.Release();
        await rootStart.WaitAsync(SweepDeadline);
        Assert.True((await ownership.ReleaseAsync(lease)).Succeeded);
        var afterRelease = await service.SweepAsync(new RuntimeResumptionSweepRequest()).AsTask().WaitAsync(SweepDeadline);

        Assert.Contains(afterRelease.Dispatches, dispatch =>
            dispatch.WorkflowExecutionId == "wfexec-root" && dispatch.Outcome == RuntimeResumptionDispatchOutcome.Accepted);
    }

    /// <summary>A lease that expired owns nothing: a drain that died is re-driven as before (#6232).</summary>
    [Fact]
    public async Task SweepAsync_RedrivesAnExecutionWhoseDrainLeaseExpired()
    {
        var harness = new Harness(workQueue: await QueueWithBacklogAsync("wfexec-crashed"));
        await new RuntimeExecutionOwnershipService(
                harness.Liveness,
                new FakeTimeProvider(Now - TimeSpan.FromMinutes(2)),
                new RuntimeExecutionOwnershipOptions { OwnerId = "owner-crashed", LeaseDuration = TimeSpan.FromMinutes(1) })
            .AcquireAsync("wfexec-crashed");

        var result = await harness.Service.SweepAsync(new RuntimeResumptionSweepRequest());

        var dispatch = Assert.Single(result.Dispatches);
        Assert.Equal(("wfexec-crashed", RuntimeResumptionDispatchOutcome.Accepted), (dispatch.WorkflowExecutionId, dispatch.Outcome));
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
        private int _held;

        public Task Holding => _holding.Task;
        public List<WorkflowExecutionCommandEnvelope> Processed { get; } = [];

        public void Release() => _released.TrySetResult();

        public async ValueTask<WorkflowExecutionCommandProcessResult> ProcessAsync(WorkflowExecutionCommandEnvelope envelope, CancellationToken cancellationToken = default)
        {
            lock (Processed) Processed.Add(envelope);
            if (envelope.WorkflowExecutionId == heldWorkflowExecutionId && Interlocked.Exchange(ref _held, 1) == 0)
            {
                _holding.TrySetResult();
                await _released.Task.WaitAsync(cancellationToken);
            }

            return WorkflowExecutionCommandProcessResult.NoDrain;
        }
    }
}
