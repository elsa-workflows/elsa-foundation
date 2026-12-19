using System.Text.Json.Nodes;
using Elsa.Activities.Primitives;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHosting;
using Kernel.Native;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>Which published workflows may run their first burst on the local owner before the run is recorded.</summary>
public sealed class KernelFirstBurstGateTests
{
    private static bool Admits(Node root) => KernelPublishedRunDispatcher.IsOwnerFirstBurst(Wf.Workflow("gate", root));

    [Fact]
    public void The_stock_WriteLine_registration_declares_first_burst()
    {
        var services = new ServiceCollection();
        new ActivitiesPrimitivesFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        var declaration = provider.GetServices<RuntimeActivityRegistration>()
            .Single(candidate => candidate.ActivityType == typeof(Elsa.Activities.Primitives.Activities.WriteLine));
        var registration = Assert.Single(new LegacyActivitySource([declaration], provider).Activities());

        Assert.True(registration.Descriptor.EffectFree);
        Assert.Null(NativeExecutableMapper.FindPrototype(registration));
    }

    [Fact]
    public void The_registered_trait_takes_precedence_over_the_native_type()
    {
        Assert.True(Admits(new Node("eligible", typeof(Inline)) { RegisteredFirstBurst = true }));
        Assert.False(Admits(new Node("undeclared", typeof(WriteLine)) { RegisteredFirstBurst = false }));
        Assert.False(Admits(TestWf.AsBackground(new Node("background", typeof(SendHttpRequest)) { RegisteredFirstBurst = true })));
        Assert.False(Admits(new Node("external", typeof(RegisteredLeaf))
        {
            Hosted = new HostedActivityRef("Tests.External", External: true),
            RegisteredFirstBurst = true
        }));
    }

    [Fact]
    public void Declared_activity_types_with_literal_inputs_are_admitted()
    {
        Assert.True(Admits(TestWf.Sequence("root", TestWf.WriteLine("one", "first"), TestWf.WriteLine("two", "second"))));
        Assert.True(Admits(TestWf.Parallel("fork", null, TestWf.WriteLine("left", "l"), TestWf.WriteLine("right", "r"))));
        Assert.True(Admits(TestWf.Parallel("fork", 1, TestWf.WriteLine("left", "l"), TestWf.WriteLine("right", "r"))));
        Assert.True(Admits(TestWf.Sequence("root", TestWf.Parallel("fork", null, TestWf.Sequence("branch", TestWf.WriteLine("deep", "d")), TestWf.WriteLine("flat", "f")))));
        Assert.True(Admits(TestWf.Sequence("empty")));
        Assert.True(Admits(TestWf.WriteLine("null-text", Binding.Literal(null))));
    }

    [Fact]
    public void The_declaration_is_on_the_activity_type()
    {
        Assert.True(typeof(Sequence).IsDefined(typeof(EffectFreeAttribute), false));
        Assert.True(typeof(Kernel.Native.Parallel).IsDefined(typeof(EffectFreeAttribute), false));
        Assert.True(typeof(WriteLine).IsDefined(typeof(EffectFreeAttribute), false));
        // A Delay waits, so it is not effect-free. It declares that its wait is a timer of the workflow itself.
        Assert.True(typeof(Delay).IsDefined(typeof(TimerWaitAttribute), false));
        foreach (var type in new[] { typeof(Event), typeof(Kernel.Native.Timer), typeof(Cron), typeof(Sequence), typeof(WriteLine), typeof(DispatchWorkflow) })
            Assert.False(type.IsDefined(typeof(TimerWaitAttribute), false), type.Name);
        // None of these is effect-free: loops, waits, output, scripts and anything that sends or calls out.
        foreach (var type in new[] { typeof(While), typeof(For), typeof(ForEach), typeof(Do), typeof(Delay), typeof(Event), typeof(Kernel.Native.Timer),
            typeof(PublishEvent), typeof(DispatchWorkflow), typeof(Elsa.Activities.Scripting.Activities.RunJavaScript), typeof(SendEmail), typeof(CallService), typeof(HttpEndpoint),
            typeof(WriteLines), typeof(If), typeof(Switch), typeof(Flowchart) })
            Assert.False(type.IsDefined(typeof(EffectFreeAttribute), false), type.Name);
    }

    [Fact]
    public void An_undeclared_activity_type_anywhere_keeps_the_workflow_out()
    {
        Assert.False(Admits(TestWf.Sequence("root", TestWf.WriteLine("one", "first"), Wf.Node<Event>("wait"))));
        Assert.False(Admits(TestWf.Parallel("fork", null, TestWf.WriteLine("left", "l"), Wf.Node<Kernel.Native.Timer>("right"))));
        Assert.False(Admits(TestWf.While("loop", true, TestWf.WriteLine("body", "again"))));
        Assert.False(Admits(TestWf.WriteLines("lines", Binding.Literal(new[] { "a", "b" }))));
    }

    [Fact]
    public void A_delay_with_a_literal_duration_is_admitted()
    {
        Assert.True(Admits(TestWf.Sequence("root", TestWf.WriteLine("before", "b"), TestWf.Delay("wait", 100), TestWf.WriteLine("after", "a"))));
        Assert.True(Admits(TestWf.Delay("only", 1)));
        // The gate does not count timers. A burst that arms two is refused by the owner and recorded by durable admission.
        Assert.True(Admits(TestWf.Parallel("fork", null, TestWf.Delay("left", 100), TestWf.Delay("right", 100))));
        Assert.False(Admits(TestWf.Sequence("root", TestWf.Delay("wait", Binding.Expr("50 + 50")))));
    }

    [Fact]
    public void An_input_that_is_not_a_short_literal_keeps_the_workflow_out()
    {
        Assert.False(Admits(TestWf.WriteLine("variable", Binding.Var("name"))));
        Assert.False(Admits(TestWf.WriteLine("expression", Binding.Expr("1 + 1"))));
        Assert.False(Admits(TestWf.WriteLine("host", Binding.Host("JavaScript", "'text'"))));
        Assert.False(Admits(TestWf.WriteLine("result", Binding.Result("other"))));
        Assert.False(Admits(TestWf.WriteLine("object", Binding.Literal(new JsonObject { ["text"] = "nested" }))));
        Assert.False(Admits(TestWf.WriteLine("array", Binding.Literal(new JsonArray("a")))));
        Assert.True(Admits(TestWf.WriteLine("long", new string('x', 4_096))));
        Assert.False(Admits(TestWf.WriteLine("longer", new string('x', 4_097))));
        // A literal that is not a string is measured by its JSON text.
        Assert.True(Admits(TestWf.WriteLine("number", Binding.Literal(JsonNode.Parse("1" + new string('0', 4_095))))));
        Assert.False(Admits(TestWf.WriteLine("long-number", Binding.Literal(JsonNode.Parse("1" + new string('0', 4_096))))));
    }

    [Fact]
    public void More_than_32_nodes_keep_the_workflow_out()
    {
        Node Lines(int count) => TestWf.Sequence("root", [.. Enumerable.Range(0, count).Select(index => TestWf.WriteLine("line-" + index, "text"))]);
        Assert.True(Admits(Lines(31)));
        Assert.False(Admits(Lines(32)));
    }
}
