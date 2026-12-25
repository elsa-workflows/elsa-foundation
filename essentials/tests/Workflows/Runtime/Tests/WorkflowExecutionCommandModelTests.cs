using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed class WorkflowExecutionCommandModelTests
{
    private readonly DateTimeOffset _now = new(2026, 6, 11, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void CommandEnvelope_CarriesIdempotencyAndSequenceForDelivery()
    {
        var command = NewCommand(WorkflowExecutionCommandKind.ContinueVolatileWait);
        var envelope = new WorkflowExecutionCommandEnvelope(
            envelopeId: "envelope-1",
            workflowExecutionId: "wfexec-1",
            command: command,
            idempotencyKey: "wfexec-1:command-1",
            deliveryMode: WorkflowExecutionCommandDeliveryMode.AtLeastOnce,
            enqueuedAt: _now,
            sequence: 42,
            metadata: new Dictionary<string, string> { ["provider"] = "in-process" });

        Assert.Equal("wfexec-1", envelope.WorkflowExecutionId);
        Assert.Same(command, envelope.Command);
        Assert.Equal("wfexec-1:command-1", envelope.IdempotencyKey);
        Assert.Equal(42, envelope.Sequence);
        Assert.Equal(WorkflowExecutionCommandDeliveryMode.AtLeastOnce, envelope.DeliveryMode);
        Assert.Equal("in-process", envelope.Metadata["provider"]);
    }

    [Fact]
    public void CommandEnvelope_RejectsInvalidDeliveryMetadata()
    {
        Assert.Throws<ArgumentException>(() => new WorkflowExecutionCommandEnvelope(
            envelopeId: "envelope-1",
            workflowExecutionId: "wfexec-1",
            command: NewCommand(),
            idempotencyKey: " ",
            deliveryMode: WorkflowExecutionCommandDeliveryMode.AtLeastOnce,
            enqueuedAt: _now));

        Assert.Throws<ArgumentOutOfRangeException>(() => new WorkflowExecutionCommandEnvelope(
            envelopeId: "envelope-1",
            workflowExecutionId: "wfexec-1",
            command: NewCommand(),
            idempotencyKey: "wfexec-1:command-1",
            deliveryMode: WorkflowExecutionCommandDeliveryMode.AtLeastOnce,
            enqueuedAt: _now,
            sequence: -1));

        Assert.Throws<ArgumentException>(() => new WorkflowExecutionCommandEnvelope(
            envelopeId: "envelope-1",
            workflowExecutionId: "wfexec-2",
            command: NewCommand(),
            idempotencyKey: "wfexec-1:command-1",
            deliveryMode: WorkflowExecutionCommandDeliveryMode.AtLeastOnce,
            enqueuedAt: _now));
    }

    [Fact]
    public void DispatchResult_AllowsReasonsForNonAcceptedOutcomes()
    {
        var accepted = new WorkflowExecutionCommandDispatchResult(
            envelopeId: "envelope-1",
            workflowExecutionId: "wfexec-1",
            status: WorkflowExecutionCommandDispatchStatus.Accepted,
            recordedAt: _now);

        var duplicate = new WorkflowExecutionCommandDispatchResult(
            envelopeId: "envelope-duplicate",
            workflowExecutionId: "wfexec-1",
            status: WorkflowExecutionCommandDispatchStatus.Duplicate,
            recordedAt: _now,
            reason: "Idempotency key already processed");

        var rejected = new WorkflowExecutionCommandDispatchResult(
            envelopeId: "envelope-2",
            workflowExecutionId: "wfexec-1",
            status: WorkflowExecutionCommandDispatchStatus.Rejected,
            recordedAt: _now,
            reason: "Workflow execution paused");

        Assert.Equal(WorkflowExecutionCommandDispatchStatus.Accepted, accepted.Status);
        Assert.Equal("Idempotency key already processed", duplicate.Reason);
        Assert.Equal("Workflow execution paused", rejected.Reason);
        Assert.ThrowsAny<ArgumentException>(() => new WorkflowExecutionCommandDispatchResult(
            envelopeId: "envelope-3",
            workflowExecutionId: "wfexec-1",
            status: WorkflowExecutionCommandDispatchStatus.Rejected,
            recordedAt: _now));
        Assert.ThrowsAny<ArgumentException>(() => new WorkflowExecutionCommandDispatchResult(
            envelopeId: "envelope-3b",
            workflowExecutionId: "wfexec-1",
            status: WorkflowExecutionCommandDispatchStatus.Deferred,
            recordedAt: _now));
        Assert.Throws<ArgumentException>(() => new WorkflowExecutionCommandDispatchResult(
            envelopeId: "envelope-duplicate-blank",
            workflowExecutionId: "wfexec-1",
            status: WorkflowExecutionCommandDispatchStatus.Duplicate,
            recordedAt: _now,
            reason: " "));
        Assert.Throws<ArgumentException>(() => new WorkflowExecutionCommandDispatchResult(
            envelopeId: "envelope-4",
            workflowExecutionId: "wfexec-1",
            status: WorkflowExecutionCommandDispatchStatus.Accepted,
            recordedAt: _now,
            reason: "No reason allowed"));
    }

    private WorkflowExecutionCommand NewCommand(WorkflowExecutionCommandKind kind = WorkflowExecutionCommandKind.RunSchedulerWork)
    {
        using var document = JsonDocument.Parse("""{"workItemId":"work-1"}""");
        return new(
            CommandId: "command-1",
            WorkflowExecutionId: "wfexec-1",
            Kind: kind,
            EnqueuedAt: _now,
            Payload: document.RootElement.Clone(),
            Metadata: new Dictionary<string, string>());
    }
}
