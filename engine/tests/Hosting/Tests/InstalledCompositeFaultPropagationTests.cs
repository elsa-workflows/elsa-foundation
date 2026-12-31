using Elsa.Workflows.Engine.Serving;
using System.Text.Json.Nodes;
using Elsa.Activities;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;
using Contract = Elsa.Actors.Core;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.Tests;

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
        var workflow = NativeExecutableMapper.Map(executable, EngineHostCapabilities.All, null,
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

    [Fact]
    public async Task A_registered_composite_receives_the_registered_childs_classification()
    {
        var (_, witness, faults) = await RunClassifiedFaultAsync("delivered");

        var callback = witness.Observed[0];
        var delivered = Assert.Single(faults, child => child.Node == "first");
        Assert.Equal(delivered.Frame, callback.Activation);
        Assert.Equal(delivered.Node, callback.Child);
        Assert.Equal(delivered.Tag, callback.Tag);
        Assert.Equal(new ActivityFault(ChildFault.Code, ChildFault.Message, category: ChildFault.Category, faultType: ChildFault.FaultType),
            callback.Fault);
    }

    [Theory]
    [InlineData("classified-direct", "tests.parent", "The parent faulted.", "Review", "Rejected")]
    [InlineData("delivered", "tests.child", "The branch failed.", "Order", "Invalid")]
    public async Task A_registered_composite_preserves_the_classification_it_faults_with(string mode, string code, string message,
        string category, string faultType)
    {
        var (turn, _, faults) = await RunClassifiedFaultAsync(mode);

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal(ChildFault.Code, turn.SubStatus);
        Assert.Equal(ChildFault, Native.Values.To<Native.ActivityFault>(turn.Output));
        Assert.Equal(new Native.ActivityFault(code, message) { Category = category, FaultType = faultType },
            Assert.Single(faults, child => child.Node == "fork").Fault);
    }

    private static readonly Native.ActivityFault ChildFault = new("tests.child", "The branch failed.")
    {
        Category = "Order",
        FaultType = "Invalid",
        IsFinal = true
    };

    private static async Task<(NativeTurn Turn, FaultWitness Witness, IReadOnlyList<Native.ChildFaulted> Faults)> RunClassifiedFaultAsync(string mode)
    {
        var witness = new FaultWitness(mode);
        using var services = RegisteredParallelTests.Host.BuildServices(collection =>
            collection.AddSingleton(witness).AddActivity<ModuleFork>());
        var registry = services.GetRequiredService<IActivityRegistry>();
        var child = Node("first", Types.Fault,
            [Literal("code", ChildFault.Code, "String"), Literal("message", ChildFault.Message, "String"),
             Literal("category", ChildFault.Category, "String"), Literal("faultType", ChildFault.FaultType, "String")]);
        var leaf = NativeExecutableMapper.Map(Executable(child), EngineHostCapabilities.All, null, activityRegistry: registry);
        var leafTurn = await NativeTurn.StartAsync(leaf);
        Assert.Equal(Contract.ActorStatus.Faulted, leafTurn.Status);
        Assert.Equal(ChildFault, Native.Values.To<Native.ActivityFault>(leafTurn.Output));

        var root = ForkNode("outer", ForkNode("fork", child));
        var workflow = NativeExecutableMapper.Map(Executable(root), EngineHostCapabilities.All, null, activityRegistry: registry);
        var runner = new FaultObservingComposites(new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>()));
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            HostedComposites = runner
        });
        var turn = await NativeTurn.StartAsync(model, workflow);
        Assert.Equal(ChildFault, Assert.Single(runner.Faults, found => found.Node == "first").Fault);
        return (turn, witness, runner.Faults);

        static ExecutableNode ForkNode(string id, ExecutableNode nested) =>
            Node(id, Fork, descriptorType: ActivityRegistry.CatalogConsumer, slots: [Slot("Branches", nested)]);
    }

    // Observe the actual parent fault before the outer composite adapter projects it again.
    private sealed class FaultObservingComposites(Native.INativeHostedComposites inner) : Native.INativeHostedComposites
    {
        public List<Native.ChildFaulted> Faults { get; } = [];

        public void Execute(Native.NativeHostedComposite composite, Native.CompositeContext context) => inner.Execute(composite, context);

        public void OnChildCompleted(Native.NativeHostedComposite composite, Native.CompositeContext context, Native.ChildCompleted child) =>
            inner.OnChildCompleted(composite, context, child);

        public void OnChildFaulted(Native.NativeHostedComposite composite, Native.CompositeContext context, Native.ChildFaulted child)
        {
            Faults.Add(child);
            inner.OnChildFaulted(composite, context, child);
        }

        public string? IterationOf(Native.NativeHostedComposite composite, JsonNode? state, Native.NativeChildActivation child) =>
            inner.IterationOf(composite, state, child);
    }

    private static ExecutableNode Broken(string id) =>
        Node(id, Types.Fault, [Literal("code", "tests.child", "String"), Literal("message", "The branch failed.", "String")]);

    public sealed class FaultWitness(string mode)
    {
        public string Mode { get; } = mode;
        public List<ChildFaulted> Observed { get; } = [];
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
            witness.Observed.Add(child);
            if (witness.Mode == "classified-direct")
            {
                context.Fault(new ActivityFault("tests.parent", "The parent faulted.", category: "Review", faultType: "Rejected"));
                return;
            }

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
