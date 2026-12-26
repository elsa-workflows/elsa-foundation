using Elsa.Workflows.Runtime.Core.Models;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed class WorkflowExecutableStartContractTests
{
    private static readonly WorkflowExecutableIdentity Executable = new(
        "child-artifact",
        "child-definition",
        "child-version",
        "1",
        "child-full-hash");

    [Fact]
    public void StartPolicyContext_ContainsOnlyTypedImmutableStartFacts()
    {
        var context = new WorkflowExecutableStartPolicyContext(
            Executable,
            WorkflowExecutableStartAuthorityKind.StandaloneTrigger,
            "runtime",
            WorkflowExecutionAuthoritySnapshot.CreateRoot("runtime"),
            WorkflowRunKind.PublishedRun,
            tenantId: "tenant-1",
            partition: new WorkflowExecutionPartition("partition-1"),
            dispatchNestingDepth: 4);

        Assert.Same(Executable, context.Executable);
        Assert.Equal(WorkflowExecutableStartAuthorityKind.StandaloneTrigger, context.AuthorityKind);
        Assert.Equal("runtime", context.RequestedBy);
        Assert.Equal("tenant-1", context.TenantId);
        Assert.Equal("partition-1", context.Partition!.Value);
        Assert.Equal(4, context.DispatchNestingDepth);
        Assert.DoesNotContain(typeof(WorkflowExecutableStartPolicyContext).GetProperties(), property =>
            property.Name is "Inputs" or "Variables" or "StimulusInput");
    }

    [Fact]
    public void StartPolicyDecision_RequiresClassifiableSafeDenial()
    {
        var allow = WorkflowExecutableStartDecision.Allow();
        var deny = WorkflowExecutableStartDecision.Deny("artifact.start.denied", "Starts are disabled for this artifact.");

        Assert.True(allow.IsAllowed);
        Assert.False(deny.IsAllowed);
        Assert.Equal("artifact.start.denied", deny.ReasonCode);
        Assert.Equal("Starts are disabled for this artifact.", deny.Message);
        Assert.Throws<ArgumentException>(() => WorkflowExecutableStartDecision.Deny(" ", "safe"));
        Assert.Throws<ArgumentException>(() => WorkflowExecutableStartDecision.Deny("reason", " "));
    }

}
