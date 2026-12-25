using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed class RuntimeWaitIntentContractTests
{
    private readonly DateTimeOffset _now = new(2026, 6, 11, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void WaitDependentPostCommitIntent_ReferencesWaitRegistrationAndFailurePolicy()
    {
        var intent = NewIntent(
            dependsOnWaitRegistrationId: "wait-1",
            failurePolicy: RuntimeWaitDependentIntentFailurePolicy.Compensate);

        Assert.True(intent.IsWaitDependent);
        Assert.Equal("wait-1", intent.DependsOnWaitRegistrationId);
        Assert.Equal(RuntimeWaitDependentIntentFailurePolicy.Compensate, intent.WaitFailurePolicy);
    }

    [Fact]
    public void WaitDependentPostCommitIntent_StillRequiresFailurePolicy()
    {
        var exception = Assert.Throws<ArgumentException>(() => NewIntent(dependsOnWaitRegistrationId: "wait-1"));

        Assert.Contains("wait-dependent post-commit intent", exception.Message);
    }

    [Fact]
    public void PostCommitIntent_RejectsFailurePolicyWithoutWaitDependency()
    {
        var exception = Assert.Throws<ArgumentException>(() => NewIntent(
            dependsOnWaitRegistrationId: null,
            failurePolicy: RuntimeWaitDependentIntentFailurePolicy.FaultWorkflow));

        Assert.Contains("wait registration dependency", exception.Message);
    }

    [Fact]
    public void RuntimeWaitDependentIntentFailurePolicy_IncludesLockedOptions()
    {
        var names = Enum.GetNames<RuntimeWaitDependentIntentFailurePolicy>();

        Assert.Contains(nameof(RuntimeWaitDependentIntentFailurePolicy.FaultWorkflow), names);
        Assert.Contains(nameof(RuntimeWaitDependentIntentFailurePolicy.CompleteWithFailureResult), names);
        Assert.Contains(nameof(RuntimeWaitDependentIntentFailurePolicy.CancelWait), names);
        Assert.Contains(nameof(RuntimeWaitDependentIntentFailurePolicy.Compensate), names);
        Assert.Contains(nameof(RuntimeWaitDependentIntentFailurePolicy.KeepWaitingManualIntervention), names);
    }

    [Fact]
    public void RuntimeWaitDependentIntentFailurePolicy_PreservesExistingOrdinals()
    {
        Assert.Equal(0, (int)RuntimeWaitDependentIntentFailurePolicy.FaultWorkflow);
        Assert.Equal(1, (int)RuntimeWaitDependentIntentFailurePolicy.CompleteWithFailureResult);
        Assert.Equal(2, (int)RuntimeWaitDependentIntentFailurePolicy.CancelWait);
        Assert.Equal(3, (int)RuntimeWaitDependentIntentFailurePolicy.KeepWaitingManualIntervention);
        Assert.Equal(4, (int)RuntimeWaitDependentIntentFailurePolicy.Compensate);
    }

    private RuntimePostCommitIntent NewIntent(
        string? dependsOnWaitRegistrationId = null,
        RuntimeWaitDependentIntentFailurePolicy? failurePolicy = null)
    {
        using var document = JsonDocument.Parse("""{"signal":"sent"}""");
        return new RuntimePostCommitIntent(
            intentId: "intent-1",
            workflowExecutionId: "wfexec-1",
            kind: "DispatchSignal",
            recordedAt: _now,
            activityExecutionId: "actexec-1",
            idempotencyKey: "checkpoint-1:intent-1",
            payload: document.RootElement,
            metadata: new Dictionary<string, string>(),
            dependsOnWaitRegistrationId: dependsOnWaitRegistrationId,
            waitFailurePolicy: failurePolicy);
    }
}
