using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// Spec 1255 at the kernel host's mapping: a Dispatch Workflow whose target an expression gives. A published run takes
/// the expression as the node's target. A Test Run of the same parent starts the published target (the spec's row
/// G18); the host maps a Test Run's executable with exact child pins required, and a computed target has no pin (FR-010).
/// </summary>
public sealed class ComputedDispatchTargetTestRunMappingTests
{
    private static Elsa.Workflows.Runtime.Core.Models.WorkflowExecutable Parent() => Executable(Node("dispatch", Types.Dispatch,
        [Expression("WorkflowDefinitionId", "JavaScript", "'acme-handle-' + 'order'", "String"), Literal("WaitForCompletion", true, "Boolean")]));

    [Fact]
    public void A_published_run_maps_the_expression_as_the_dispatch_s_target()
    {
        var workflow = NativeExecutableMapper.Map(Parent());

        var target = Assert.IsType<Native.HostExpressionBinding>(workflow.Root.Inputs["Workflow"]);
        Assert.Equal(("JavaScript", "'acme-handle-' + 'order'"), (target.Language, target.Text));
        Assert.Null(workflow.Root.TestRunChild);
    }

    [Fact(Skip = "#6762: mapping the parent for a Test Run is refused ('Node 'dispatch': A Test Run can dispatch only an exactly pinned child with Wait for completion enabled.').")]
    public void A_Test_Run_maps_a_waited_dispatch_whose_target_is_an_expression()
    {
        // As KernelDirectTestRunDispatcher maps a Test Run's executable on a host that takes attached Test Runs.
        var refusal = Record.Exception(() => NativeExecutableMapper.Map(Parent(), KernelHostCapabilities.All, definition: null,
            scopedHttpTransport: true, requireTestRunChildren: true));

        Assert.True(refusal is null, refusal?.Message);
    }
}
