using Elsa.Activities;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class InstalledCompositeFaultPropagationTests
{
    private const string Fork = "Tests.FaultPropagatingFork";

    [Theory]
    [InlineData("delivered", true, false)]
    [InlineData("synthetic", false, true)]
    [InlineData("stale", false, true)]
    [InlineData("direct", false, false)]
    public async Task A_module_can_propagate_only_the_current_delivered_child_fault(string mode, bool siblingRuns, bool refused)
    {
        var witness = new FaultWitness(mode);
        using var services = RegisteredParallelTests.Host.BuildServices(collection =>
            collection.AddSingleton(witness).AddActivity<ModuleFork>());
        var sibling = WriteLine("sibling", Literal("text", "ran"));
        var children = mode == "stale" ? new[] { Broken("first"), Broken("second"), sibling } : [Broken("first"), sibling];
        var root = Node("fork", Fork, descriptorType: ActivityRegistry.CatalogConsumer,
            slots: [Slot("Branches", children)]);
        var executable = WithIncidentStrategy(Executable(root), IncidentStrategyBuiltIns.FaultReference);
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null,
            activityRegistry: services.GetRequiredService<IActivityRegistry>());
        Assert.Equal(typeof(Native.HostedComposite), workflow.Root.Type);
        using var output = new StringWriter();
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            ConsoleOutput = output,
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>())
        });

        var turn = await NativeTurn.StartAsync(model, workflow);

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("tests.child", turn.SubStatus);
        Assert.Equal(siblingRuns ? "ran" + Environment.NewLine : "", output.ToString());
        var incidents = turn.Recorded.Select(entry => entry.ToString()).Where(entry => entry.StartsWith("i:", StringComparison.Ordinal));
        var expected = mode == "stale" ? new[] { "first", "second", "fork" } : ["first", "fork"];
        Assert.Equal(expected, incidents.Select(entry => entry.Split(':')[^1]));
        Assert.Equal(refused, witness.Refusal is not null);
        if (refused)
            Assert.Equal("The composite can propagate only the fault delivered to its current callback.", witness.Refusal);
    }

    private static ExecutableNode Broken(string id) =>
        Node(id, Types.Fault, [Literal("code", "tests.child", "String"), Literal("message", "The branch failed.", "String")]);

    public sealed class FaultWitness(string mode)
    {
        public string Mode { get; } = mode;
        public ChildFaulted? EarlierFault { get; set; }
        public string? Refusal { get; set; }
    }

    [Activity(Fork), Version("1.0.0")]
    [ActivityChildSlot("Branches", "branches", "Branches", ActivityChildSlotCardinalities.Many)]
    public sealed class ModuleFork(FaultWitness witness) : CompositeActivity
    {
        public override void Execute(CompositeContext context)
        {
            foreach (var child in context.Children("Branches"))
                context.Schedule(child);
        }

        public override void OnChildCompleted(CompositeContext context, ChildCompleted child) { }

        public override void OnChildFaulted(CompositeContext context, ChildFaulted child)
        {
            if (witness.Mode == "direct")
            {
                context.Fault(child.Fault);
                return;
            }

            var fault = child;
            if (witness.Mode == "synthetic")
                fault = child with { };
            else if (witness.Mode == "stale")
            {
                if (witness.EarlierFault is not { } earlier)
                {
                    witness.EarlierFault = child;
                    return;
                }
                fault = earlier;
            }

            try { context.PropagateChildFault(fault); }
            catch (InvalidOperationException failure)
            {
                witness.Refusal = failure.Message;
                throw;
            }
        }
    }
}
