using Elsa.Workflows.Engine.Serving;
using System.Text.Json.Nodes;
using Elsa.Expressions;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript;
using Elsa.Expressions.JavaScript.Jint;
using Elsa.Workflows.Engine.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;
using Contract = Elsa.Workflows.Engine.Contracts;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>
/// Spec 1256 FR-007 to FR-009: the engine's ForEach honours Expose index. With it off, the body sees no currentIndex,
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
        var workflow = MapShipped(Executable(root));

        var turn = await RunAsync(workflow);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(expected, turn.Output!["seen"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(null, "2")]        // not set: exposed, as before
    [InlineData("false", "undefined")]
    [InlineData("true", "2")]
    public async Task Expose_index_unset_or_as_text_reads_as_the_publication_reads_it(string? exposeIndex, string expected)
    {
        var all = new VariableReadFallback([]);
        var inputs = exposeIndex is null
            ? new[] { Literal("Collection", new[] { "a", "b", "c" }) }
            : [Literal("Collection", new[] { "a", "b", "c" }), Literal("ExposeIndex", exposeIndex, "String")];
        var root = Node("each", Types.ForEach, inputs, Structure("elsa.foreach.structure", new { body = "pass" }),
            [Slot("ForEach.Body", SetOutput("pass", "seen", Expression("value", "JavaScript", "String(variables.currentIndex)", "String", fallback: all)))]);
        var workflow = MapShipped(Executable(root));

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

        var refused = Assert.Throws<NativeMappingRefusedException>(() => MapShipped(Executable(root)));

        Assert.Contains("loop 'each' is read, but that loop hides its index", refused.Message, StringComparison.Ordinal);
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
        var workflow = MapShipped(Executable(root));

        var turn = await NativeTurn.StartAsync(workflow);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("{\"outerIndex\":1,\"innerItem\":\"z\"}", Native.Conversions.Text(turn.Output));
    }

    private static async Task<NativeTurn> RunAsync(Native.Workflow workflow)
    {
        var services = new ServiceCollection();
        new ExpressionsFeature().ConfigureServices(services);
        new JavaScriptFeature().ConfigureServices(services);
        new JintFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        return await NativeTurn.StartAsync(workflow, new FixtureNativeOptions { Expressions = new PortableNativeExpressions(() => (provider, new MappedRunTests.NoLifetime()), new MappedRunTests.Warnings()) });
    }
}
