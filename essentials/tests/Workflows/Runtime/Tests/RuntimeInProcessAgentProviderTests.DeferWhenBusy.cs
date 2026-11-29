using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executions;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed partial class RuntimeInProcessAgentProviderTests
{
    /// <summary>
    /// #6232: a caller that asks not to wait is answered Deferred, marked mailbox-busy, while another turn runs; nothing
    /// is admitted and its key is not consumed. A caller that may wait still queues behind the running turn, unchanged.
    /// </summary>
    [Fact]
    public async Task EnqueueAsync_DefersWhenBusyOnlyWhenAskedAndOtherwiseWaitsForTheRunningTurn()
    {
        var executor = new TurnHoldingExecutor();
        var agent = await new InProcessWorkflowExecutionActorProvider(executor).GetAgentAsync(new WorkflowExecutionActorActivationRequest(
            "wfexec-held", WorkflowExecutionActorActivationReason.Recovery, DateTimeOffset.UnixEpoch, "test", WorkflowExecutionActorCapabilities.InProcessMailbox));
        var running = agent.EnqueueAsync(HeldEnvelope("first")).AsTask();
        await executor.Holding;

        var deferred = await agent.EnqueueAsync(HeldEnvelope("deferred"), new WorkflowExecutionCommandDispatchOptions { DeferWhenBusy = true });
        var waiting = agent.EnqueueAsync(HeldEnvelope("waiting")).AsTask();

        Assert.Equal(WorkflowExecutionCommandDispatchStatus.Deferred, deferred.Status);
        Assert.Equal("true", deferred.Metadata[RuntimeMetadataKeys.DispatchMailboxBusy]);
        Assert.False(waiting.IsCompleted);
        executor.Release();
        Assert.Equal(WorkflowExecutionCommandDispatchStatus.Accepted, (await waiting.WaitAsync(TimeSpan.FromSeconds(30))).Status);
        await running.WaitAsync(TimeSpan.FromSeconds(30));

        // The deferred key was not consumed: the same envelope is admitted once the mailbox is free.
        var retried = await agent.EnqueueAsync(HeldEnvelope("deferred"), new WorkflowExecutionCommandDispatchOptions { DeferWhenBusy = true });
        Assert.Equal(WorkflowExecutionCommandDispatchStatus.Accepted, retried.Status);
        Assert.Equal(["first", "waiting", "deferred"], executor.Processed);
    }

    private static WorkflowExecutionCommandEnvelope HeldEnvelope(string envelopeId)
    {
        var metadata = new Dictionary<string, string>();
        return new WorkflowExecutionCommandEnvelope(
            envelopeId: envelopeId,
            workflowExecutionId: "wfexec-held",
            command: new WorkflowExecutionCommand($"command-{envelopeId}", "wfexec-held", WorkflowExecutionCommandKind.RunSchedulerWork, DateTimeOffset.UnixEpoch, null, metadata),
            idempotencyKey: $"wfexec-held:{envelopeId}",
            deliveryMode: WorkflowExecutionCommandDeliveryMode.AtLeastOnce,
            enqueuedAt: DateTimeOffset.UnixEpoch,
            metadata: metadata,
            partition: new WorkflowExecutionPartition(WorkflowExecutionPartition.DefaultValue));
    }

    /// <summary>Holds the first command's turn until released, as a long drain holds the mailbox.</summary>
    private sealed class TurnHoldingExecutor : IWorkflowExecutionCommandExecutor
    {
        private readonly TaskCompletionSource _holding = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<string> _processed = [];

        public Task Holding => _holding.Task;

        public IReadOnlyList<string> Processed
        {
            get { lock (_processed) return _processed.ToArray(); }
        }

        public void Release() => _released.TrySetResult();

        public async ValueTask<WorkflowExecutionCommandProcessResult> ProcessAsync(WorkflowExecutionCommandEnvelope envelope, CancellationToken cancellationToken = default)
        {
            bool first;
            lock (_processed)
            {
                first = _processed.Count == 0;
                _processed.Add(envelope.EnvelopeId);
            }

            if (first)
            {
                _holding.TrySetResult();
                await _released.Task.WaitAsync(cancellationToken);
            }

            return WorkflowExecutionCommandProcessResult.NoDrain;
        }
    }
}
