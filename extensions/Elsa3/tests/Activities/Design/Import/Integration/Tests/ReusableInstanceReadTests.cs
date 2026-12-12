using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// Elsa 3's <c>getWorkflowInstanceId()</c> and <c>getCorrelationId()</c> convert to a workflow-instance parameter
/// (spec 247), which reads the running instance rather than a value the graph would have to hold, so a reusable body may
/// use them. The readiness guide (docs/reference/elsa3-migration-readiness.md) relies on this proof.
/// </summary>
public sealed class ReusableInstanceReadTests
{
    [Fact]
    public async Task A_reusable_body_reads_the_running_instance_id_and_correlation_id()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var (apply, items, caller) = await host.ImportCalledAsync("import-instance-reader", "instance-reader-v1", null, "reusable-reads-instance");
        Assert.True((int)apply.StatusCode < 300, apply.Body.ToJsonString());
        var reusable = items.Single(item => (bool?)item["isReusable"] == true);

        var run = await host.RunAsync(caller);

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Contains(run.Activities, state =>
            state.ActivityType == Elsa3ImportHost.Required(reusable, "activityTypeKey") && state.Status == ActivityExecutionStatus.Completed);
        var executed = run.Activities.Select(activity => activity.ExecutableNodeId).ToArray();
        Assert.Contains(await host.ResolveBodyNodeIdAsync(caller, "approved"), executed);
        Assert.DoesNotContain(await host.ResolveBodyNodeIdAsync(caller, "rejected"), executed);
    }
}
