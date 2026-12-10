using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// Spec 1228 User Story 6 (T039): an Elsa 3 script result bound to a Flow Decision's boolean condition imports, publishes
/// (never with <c>VF-COER-001</c>) and takes the branch Elsa 3 took, because the script shows it returns a boolean. The
/// per-kind import decisions (a matching kind converts; another or an unknown kind is refused at import) are covered in
/// the converter's <c>Elsa3ScriptResultIntoTypedInputTests</c>.
/// </summary>
public sealed class ScriptResultIntoTypedInputTests
{
    [Theory(Skip = "#6664: publishing returns 409 definition_unsupported because the kernel host refuses the converted FlowDecision's 'Condition' binding ('This host applies no Profile conversion; only identity and numeric widening').")]
    [InlineData("reusable-reads-result", "Approved")]
    [InlineData("reusable-reads-result-false", "Rejected")]
    public async Task A_boolean_script_result_drives_the_flow_decision_as_in_elsa_3(string fixture, string outcome)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var sourceVersionId = fixture == "reusable-reads-result" ? "reader-v1" : "reader-false-v1";
        var (_, items, caller) = await host.ImportCalledAsync($"import-{fixture}", sourceVersionId, null, fixture);
        var reusable = Assert.Single(items);

        var run = await host.RunAsync(caller);

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        var activity = Assert.Single(run.Activities, state => state.ActivityType == Elsa3ImportHost.Required(reusable, "activityTypeKey"));
        Assert.Equal(ActivityExecutionStatus.Completed, activity.Status);
        var executed = run.Activities.Select(state => state.ExecutableNodeId).ToArray();
        Assert.Contains(await host.ResolveBodyNodeIdAsync(caller, outcome == "Approved" ? "approved" : "rejected"), executed);
        Assert.DoesNotContain(await host.ResolveBodyNodeIdAsync(caller, outcome == "Approved" ? "rejected" : "approved"), executed);
    }
}
