using System.Net;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// #5697: the converter refuses a For loop's captured value read into a text input and says to convert it with a
/// JavaScript expression such as <c>String(…)</c>. A workflow that follows that guidance imports, publishes and runs, and so
/// does a script that returns the number itself: the converter adds the conversion.
/// </summary>
public sealed class LoopValueScriptPublishTests(ITestOutputHelper output)
{
    [Fact]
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

    /// <summary>#6932: the variable a loop stores its value in keeps the last one after the loop, in the variable's own type.</summary>
    [Fact]
    public async Task A_step_after_the_loop_reads_the_last_value()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var import = await host.ImportSelectionAsync("import-loop-last-values", ["loop-last-values"]);
        Assert.True(import.Apply.StatusCode == HttpStatusCode.Created, import.Apply.Body.ToJsonString());
        var workflow = await host.PublishWorkflowAsync(Elsa3ImportHost.Required(import.Item("loop-last-values-v1"), "workflowVersionId"));

        var run = await host.RunAsync(workflow);

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        var values = run.Workflow!.RootVariableFrame!.Values.ToDictionary(item => item.Key, item => item.Value.InlineValue?.GetRawText());
        Assert.Equal(("3", "\"4\"", "\"south\"", "2", "\"3 4 south 2\""), (values["count"], values["text"], values["item"], values["inner"], values["seen"]));
    }

    /// <summary>
    /// #5849: the same loop inside a reusable activity. The template compiles, a caller that places it publishes, and
    /// the placed loop body reads the loop's iteration value on every pass, for For and ForEach alike.
    /// </summary>
    [Theory]
    [InlineData("reusable-for-loop-value-script", new[] { "1", "2", "3" })]
    [InlineData("reusable-foreach-loop-value-script", new[] { "a", "b", "c" })]
    public async Task A_loop_value_read_inside_a_reusable_activity_publishes_and_runs(string fixture, string[] expected)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var (apply, _, caller) = await host.ImportCalledAsync($"import-{fixture}", $"{fixture}-v1", null, fixture);
        Assert.True(apply.StatusCode == HttpStatusCode.Created, apply.Body.ToJsonString());

        var run = await host.RunAsync(await host.PublishWithRecordedValuesAsync(caller.VersionId));
        output.WriteLine(run.Describe());

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        var written = new List<string?>();
        foreach (var state in run.Activities.Where(state => state.ActivityType == "Elsa.WriteLine").OrderBy(state => state.StartedAt))
            written.Add((string?)await host.ReadStepValueAsync(state, ActivityExecutionInspectionValueSubject.ActivityInput, "text"));
        Assert.Equal(expected, written);
    }
}
