using System.Net;
using Elsa.Activities.Primitives.Activities;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// #5697: the converter refuses a For loop's captured value read into a text input and says to convert it with a
/// JavaScript expression such as <c>String(…)</c>. A workflow that follows that guidance imports, publishes and runs.
/// </summary>
public sealed class LoopValueScriptPublishTests(ITestOutputHelper output)
{
    [Fact(Skip = "#6664: the kernel host exposes no workflow variable values (RunState.Workflow.RootVariableFrame is null), so the variable 'last' cannot be read. The run completes with three passes.")]
    public async Task A_loop_value_read_through_a_script_conversion_publishes_and_runs()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var import = await host.ImportSelectionAsync("import-for-loop-value-script", ["for-loop-value-script"]);
        Assert.True(import.Apply.StatusCode == HttpStatusCode.Created, import.Apply.Body.ToJsonString());
        var workflow = await host.PublishWorkflowAsync(Elsa3ImportHost.Required(import.Item("for-loop-value-script-v1"), "workflowVersionId"));

        var run = await host.RunAsync(workflow);
        output.WriteLine(run.Describe());

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        var frame = run.Workflow!.RootVariableFrame ?? throw new Xunit.Sdk.XunitException(run.Describe());
        Assert.True(frame.Values.TryGetValue("last", out var last), string.Join(", ", frame.Values.Keys));
        Assert.Equal("\"3\"", last.InlineValue?.GetRawText());
    }

    /// <summary>
    /// #5849: the same loop inside a reusable activity. The template compiles, a caller that places it publishes, and
    /// the placed loop body reads the loop's iteration value on every pass, for For and ForEach alike.
    /// </summary>
    [Theory(Skip = "#6664: the kernel host's activity inspection carries no input value snapshots (valueSnapshots of 'text' is empty), so the text each pass wrote cannot be read. The caller completes.")]
    [InlineData("reusable-for-loop-value-script", new[] { "1", "2", "3" })]
    [InlineData("reusable-foreach-loop-value-script", new[] { "a", "b", "c" })]
    public async Task A_loop_value_read_inside_a_reusable_activity_publishes_and_runs(string fixture, string[] expected)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var (apply, _, caller) = await host.ImportCalledAsync($"import-{fixture}", $"{fixture}-v1", null, fixture);
        Assert.True(apply.StatusCode == HttpStatusCode.Created, apply.Body.ToJsonString());

        var run = await host.RunAsync(caller);
        output.WriteLine(run.Describe());

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        var written = new List<string?>();
        foreach (var state in run.Activities.Where(state => state.ActivityType == typeof(WriteLine).FullName).OrderBy(state => state.StartedAt))
            written.Add(await InputAsync(host, state, "text"));
        Assert.Equal(expected, written);
    }

    private static async Task<string?> InputAsync(Elsa3ImportHost host, ActivityExecutionInspectionSummaryProjection state, string inputKey)
    {
        var detail = await host.GetJsonAsync(
            $"runtime/workflows/instances/{Uri.EscapeDataString(state.WorkflowExecutionId)}/activity-executions/{Uri.EscapeDataString(state.ActivityExecutionId)}");
        var snapshot = detail["valueSnapshots"]?.AsArray().LastOrDefault(value => (string?)value?["inputKey"] == inputKey)
            ?? throw new Xunit.Sdk.XunitException($"Activity '{state.ExecutableNodeId}' has no '{inputKey}' input snapshot: {detail.ToJsonString()}");
        return (string?)snapshot["snapshot"];
    }
}
