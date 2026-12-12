using System.Text.Json.Nodes;
using Elsa.Expressions;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript;
using Elsa.Expressions.JavaScript.Jint;
using Elsa.Workflows.Runtime.KernelHosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// Spec 1256 FR-007 to FR-009: the kernel's ForEach honours Expose index. With it off, the body sees no currentIndex,
/// and each pass is still its own iteration.
/// </summary>
public sealed class ForEachExposeIndexTests
{
    [Theory]
    [InlineData(true, "2")]
    [InlineData(false, "undefined")]
    public async Task A_body_sees_currentIndex_only_when_the_loop_exposes_it(bool exposeIndex, string expected)
    {
        var all = new VariableReadFallback([]);
        var root = Node("each", Types.ForEach, [Literal("Collection", new[] { "a", "b", "c" }), Literal("ExposeIndex", exposeIndex, "Boolean")],
            Structure("elsa.foreach.structure", new { body = "pass" }),
            [Slot("ForEach.Body", SetOutput("pass", "seen", Expression("value", "JavaScript", "String(variables.currentIndex)", "String", fallback: all)))]);
        var workflow = NativeExecutableMapper.Map(Executable(root));

        var turn = await RunAsync(workflow);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(expected, turn.Output!["seen"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(null, "2")]        // not set: exposed, as before
    [InlineData("false", "undefined")]   // text reads as the publication reads it
    [InlineData("true", "2")]
    public async Task Expose_index_unset_or_as_text_reads_as_the_publication_reads_it(string? exposeIndex, string expected)
    {
        var all = new VariableReadFallback([]);
        var inputs = exposeIndex is null
            ? new[] { Literal("Collection", new[] { "a", "b", "c" }) }
            : [Literal("Collection", new[] { "a", "b", "c" }), Literal("ExposeIndex", exposeIndex, "String")];
        var root = Node("each", Types.ForEach, inputs, Structure("elsa.foreach.structure", new { body = "pass" }),
            [Slot("ForEach.Body", SetOutput("pass", "seen", Expression("value", "JavaScript", "String(variables.currentIndex)", "String", fallback: all)))]);
        var workflow = NativeExecutableMapper.Map(Executable(root));

        var turn = await RunAsync(workflow);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(expected, turn.Output!["seen"]!.GetValue<string>());
    }

    [Fact]
    public void A_bound_read_of_a_hidden_index_is_refused_naming_the_loop()
    {
        // A false written in Object syntax compiles to this literal while publication still declares the index, so a bound
        // read of it can reach the mapper; Native's loop has no index to give it.
        var root = Node("each", Types.ForEach, [Literal("Collection", new[] { "a" }), Literal("ExposeIndex", false, "Boolean")],
            Structure("elsa.foreach.structure", new { body = "pass" }),
            [Slot("ForEach.Body", SetOutput("pass", "index", VariableRead("value", "currentIndex", scope: "each")))]);

        var refused = Assert.Throws<NativeMappingRefusedException>(() => NativeExecutableMapper.Map(Executable(root)));

        Assert.Contains("loop 'each' is read, but that loop hides its index", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_pass_of_a_loop_that_hides_its_index_hides_it()
    {
        // The callbacks after the first pass do not read the inputs again; the decision is pinned on entry.
        var each = Native.Wf.Node<Native.ForEach>("each", ("Items", Native.Binding.Literal(new[] { "a", "b", "c" })), ("ExposeIndex", Native.Binding.Literal(false)));
        Native.Wf.With(each, Native.Wf.Sequence("pass",
            Native.Wf.SetOutput("index", "index", Native.Binding.Var("currentIndex")),
            Native.Wf.SetOutput("item", "item", Native.Binding.Var("currentItem"))));

        var turn = await NativeTurn.StartAsync(Native.Wf.Workflow("hidden-index", each));

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("{\"index\":null,\"item\":\"c\"}", Native.Conversions.Text(turn.Output));
    }

    [Fact]
    public async Task An_outer_loops_index_is_read_through_an_inner_loop_that_hides_its_own()
    {
        // The inner loop declares no currentIndex, so a read of the outer loop's index inside it reads the outer one.
        var root = Node("outer", Types.ForEach, [Literal("Collection", new[] { "a", "b" })], Structure("elsa.foreach.structure", new { body = "inner" }),
            [Slot("ForEach.Body", Node("inner", Types.ForEach, [Literal("Collection", new[] { "x", "y", "z" }), Literal("ExposeIndex", false, "Boolean")],
                Structure("elsa.foreach.structure", new { body = "pass" }),
                [Slot("ForEach.Body", Sequence("pass",
                    SetOutput("outer-index", "outerIndex", VariableRead("value", "currentIndex", scope: "outer")),
                    SetOutput("inner-item", "innerItem", VariableRead("value", "currentItem", scope: "inner"))))]))]);
        var workflow = NativeExecutableMapper.Map(Executable(root));

        var turn = await NativeTurn.StartAsync(workflow);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("{\"outerIndex\":1,\"innerItem\":\"z\"}", Native.Conversions.Text(turn.Output));
    }

    [Theory]
    [InlineData(null, 1, "1")]
    [InlineData("2", null, "2")]
    [InlineData("2", 2, null)]     // a tag and an index in the scope is no pass of this loop
    [InlineData(null, null, null)]
    public void A_pass_is_its_own_iteration_whether_or_not_its_index_is_exposed(string? tag, int? index, string? expected)
    {
        var scope = new Dictionary<string, JsonNode?> { ["currentItem"] = "b" };
        if (index is { } exposed) scope["currentIndex"] = exposed;

        Assert.Equal(expected, new Native.ForEach().IterationOf(null, tag, scope, null));
    }

    [Theory]
    [InlineData(false, null, true, true)]
    [InlineData(true, "1", false, true)]
    [InlineData(true, "1", true, false)]
    [InlineData(true, "0", false, false)]
    [InlineData(true, null, false, false)]
    [InlineData(false, "1", false, false)]     // a pass must have the shape the loop pinned on entry
    [InlineData(true, null, true, false)]
    public void A_retried_pass_is_accepted_with_or_without_its_index(bool hidesIndex, string? tag, bool indexInScope, bool accepted)
    {
        var definition = Native.Wf.ForEach("each", Native.Binding.Literal(new[] { "a", "b" }), Native.Wf.Event("pass", "go"));
        var state = new JsonObject { ["Items"] = new JsonArray("a", "b"), ["Index"] = 1 };
        if (hidesIndex) state["HidesIndex"] = true;
        var scope = new Dictionary<string, JsonNode?> { ["currentItem"] = "b" };
        if (indexInScope) scope["currentIndex"] = 1;
        var child = new Native.RetryChild("f-1", "f-2", "pass", tag, scope);
        Native.IInterventionParent parent = new Native.ForEach();

        if (accepted)
            Assert.NotNull(parent.PrepareRetry(definition, state, child));
        else
            Assert.Throws<InvalidOperationException>(() => parent.PrepareRetry(definition, state, child));
    }

    private static async Task<NativeTurn> RunAsync(Native.Workflow workflow)
    {
        var services = new ServiceCollection();
        new ExpressionsFeature().ConfigureServices(services);
        new JavaScriptFeature().ConfigureServices(services);
        new JintFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        return await NativeTurn.StartAsync(workflow, new() { Expressions = new PortableNativeExpressions(() => (provider, new MappedRunTests.NoLifetime()), new MappedRunTests.Warnings()) });
    }
}
