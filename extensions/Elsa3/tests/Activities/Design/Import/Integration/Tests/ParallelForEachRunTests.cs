using System.Net;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>#5832: an Elsa 3 ParallelForEach imports, publishes and runs a pass for each item, each with its own item and index.</summary>
public sealed class ParallelForEachRunTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Each_pass_reads_its_own_item_and_index()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var import = await host.ImportSelectionAsync("import-parallel-foreach", ["parallel-foreach"]);
        Assert.True(import.Apply.StatusCode == HttpStatusCode.Created, import.Apply.Body.ToJsonString());
        var workflow = await host.PublishWorkflowAsync(Elsa3ImportHost.Required(import.Item("parallel-foreach-v1"), "workflowVersionId"));

        var run = await host.RunAsync(workflow);
        output.WriteLine(run.Describe());

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        var seen = run.Workflow!.RootVariableFrame!.Values["seen"].InlineValue?.GetString();
        Assert.Equal("0:acme-a;1:acme-b;2:acme-c;", seen);
    }
}
