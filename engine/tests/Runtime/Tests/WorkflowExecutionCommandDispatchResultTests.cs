using Elsa.Workflows.Runtime.Core.Models;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed class WorkflowExecutionCommandDispatchResultTests
{
    private readonly DateTimeOffset _now = new(2026, 6, 11, 12, 0, 0, TimeSpan.Zero);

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
}
