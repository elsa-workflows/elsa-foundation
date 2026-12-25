using System.Text.Json;
using Elsa3.Mapping.Conversion;
using Elsa3.Mapping.Services;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// #5832: Elsa 3 ParallelForEach converts to the Elsa 4 activity of that name. What Elsa 4 does otherwise is a
/// warning, and an <c>Items</c> or a read whose Elsa 3 meaning nobody can have wanted is refused with guidance.
/// </summary>
public sealed class Elsa3ParallelForEachConversionTests
{
    private static readonly JsonElement Items = Expression("JavaScript", "return ['acme-a', 'acme-b'];", "Object");

    [Fact]
    public async Task The_loop_converts_with_its_items_its_body_and_one_warning_about_the_limits()
    {
        var result = await ConvertAsync(Loop("loop", Write("acme-notify")));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var loop = Node(result.Value!.State, "loop");
        Assert.Equal("Elsa.ParallelForEach", loop.ActivityVersionId.Split('@')[0]);
        Assert.Equal("Collection", Assert.Single(loop.Inputs).ReferenceKey);
        Assert.Equal("acme-notify", loop.Structure!.Payload.GetProperty("body").GetProperty("nodeId").GetString());
        var bounded = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.ParallelForEachBounded);
        Assert.Equal(Elsa3MigrationDiagnosticSeverity.Warning, bounded.Severity);
        Assert.Contains("1,000", bounded.Message, StringComparison.Ordinal);
        Assert.Contains("16", bounded.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.ParallelForEachNoBody);
    }

    /// <summary>Elsa 3 completed a loop over null at once, and so does Elsa 4.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Items_that_are_null_leave_the_collection_unset(bool literal)
    {
        var loop = Loop("loop", Write("acme-notify"));
        loop.AdditionalProperties["items"] = literal ? Literal(null!, "Object") : JsonSerializer.SerializeToElement<object?>(null);

        var result = await ConvertAsync(loop);

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Empty(Node(result.Value!.State, "loop").Inputs);
    }

    /// <summary>Elsa 3 read a value as text, which is no list, and ran no pass.</summary>
    [Theory]
    [InlineData("[\"acme-a\",\"acme-b\"]", "Literal")]
    [InlineData("[\"acme-a\",\"acme-b\"]", "Object")]
    [InlineData("acme", "Literal")]
    public async Task Items_written_as_a_value_are_refused(string text, string syntax)
    {
        var loop = Loop("loop", Write("acme-notify"));
        loop.AdditionalProperties["items"] = Expression(syntax, text, "Object");

        var result = await ConvertAsync(loop);

        Assert.False(result.Succeeded);
        var refusal = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract);
        Assert.Contains("ran no pass", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("JavaScript", refusal.Guidance, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_loop_without_a_body_warns_that_Elsa_3_never_completed_it()
    {
        var result = await ConvertAsync(Activity("loop", "Elsa.ParallelForEach", ("items", Items)));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.ParallelForEachNoBody);
    }

    [Fact]
    public async Task A_break_in_the_body_warns_that_it_ends_its_own_pass_only()
    {
        var result = await ConvertAsync(Loop("loop", Sequence("body", Activity("break", "Elsa.Break"))));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var warning = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.BreakStopsAtParallel);
        Assert.Contains("its own pass", warning.Message, StringComparison.Ordinal);
    }

    /// <summary>A loop inside the body takes the Break in both versions.</summary>
    [Fact]
    public async Task A_break_of_a_loop_in_the_body_is_the_same_in_both()
    {
        var inner = Activity("inner", "Elsa.While", ("condition", Literal("true", "Boolean")));
        inner.AdditionalProperties["body"] = Port(Activity("break", "Elsa.Break"));

        var result = await ConvertAsync(Loop("loop", inner));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.BreakStopsAtParallel);
    }

    [Theory]
    [InlineData("CurrentValue", "currentItem", false)]
    [InlineData("CurrentIndex", "currentIndex", false)]
    [InlineData("CurrentValue", "currentItem", true)]
    public async Task A_body_read_of_a_pass_variable_reads_the_loop(string name, string loopVariable, bool inSequence)
    {
        var read = Read(name);

        var result = await ConvertAsync(Loop("loop", inSequence ? Sequence("body", read) : read));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        AssertReadsLoop(result, "loop", loopVariable);
    }

    /// <summary>
    /// Elsa 3 started every pass before the first one went on. Where the passes have no container of their own, they wrote
    /// one shared variable, so an activity further down in the body read the last item in every pass.
    /// </summary>
    [Fact]
    public async Task A_read_below_a_body_that_is_no_container_is_refused()
    {
        var @if = Activity("if", "Elsa.If", ("condition", Literal("true", "Boolean")));
        @if.AdditionalProperties["then"] = Port(Read("CurrentValue"));

        AssertSharedPassVariable(await ConvertAsync(Loop("loop", @if)));
    }

    [Fact]
    public async Task A_read_in_a_parallel_loop_inside_another_loop_is_refused()
    {
        var outer = Activity("outer", "Elsa.ForEach", ("items", Items));
        outer.AdditionalProperties["body"] = Port(Sequence("outer-body", Loop("loop", Sequence("body", Read("CurrentValue")))));

        AssertSharedPassVariable(await ConvertAsync(outer));
    }

    /// <summary>A ForEach whose body is no container leaves its variable in the sequence around both loops, and every pass then wrote that one.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_nested_read_after_a_loop_that_left_its_variable_behind_is_refused(bool leavesVariable)
    {
        var earlier = Activity("earlier", "Elsa.ForEach", ("items", Items));
        earlier.AdditionalProperties["body"] = Port(leavesVariable ? Write("write") : Sequence("earlier-body", Write("write")));

        var result = await ConvertAsync(Sequence("both", earlier, Loop("loop", Sequence("body", Read("CurrentValue")))));

        if (leavesVariable) AssertSharedPassVariable(result);
        else AssertReadsLoop(result, "loop", "currentItem");
    }

    /// <summary>A container in the body that declares the name hides the shared variable from every read in it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_read_of_a_container_variable_with_the_same_name_is_not_a_read_of_the_shared_one(bool afterALoop)
    {
        var declaring = Sequence("declaring", Read("CurrentValue"));
        declaring.AdditionalProperties["variables"] = JsonSerializer.SerializeToElement(new[] { new { id = "own", name = "CurrentValue", typeName = "Object" } });
        var earlier = Activity("earlier", "Elsa.ForEach", ("items", Items));
        earlier.AdditionalProperties["body"] = Port(Write("write"));
        var @if = Activity("if", "Elsa.If", ("condition", Literal("true", "Boolean")));
        @if.AdditionalProperties["then"] = Port(declaring);

        var result = await ConvertAsync(afterALoop ? Sequence("both", earlier, Loop("loop", Sequence("body", declaring))) : Loop("loop", @if));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
    }

    [Fact]
    public async Task A_loop_that_only_runs_later_does_not_share_its_variable()
    {
        var later = Activity("later", "Elsa.ForEach", ("items", Items));
        later.AdditionalProperties["body"] = Port(Write("write"));

        var result = await ConvertAsync(Sequence("both", Loop("loop", Sequence("body", Read("CurrentValue"))), later));

        AssertReadsLoop(result, "loop", "currentItem");
    }

    /// <summary>The loop's own variable would hide the workflow's, so the read would change without a word.</summary>
    [Theory]
    [InlineData("currentItem")]
    [InlineData("currentIndex")]
    public async Task A_body_read_of_a_workflow_variable_named_as_a_loop_variable_is_refused(string name)
    {
        var definition = ConversionServices.Definition(Sequence("root", Loop("loop", Sequence("body", Read(name)))),
            variables: [new Elsa3Variable { Id = "shared", Name = name, TypeName = "Object" }]);

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), definition);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.ResolutionDiffers);
    }

    private static void AssertSharedPassVariable(Elsa3MigrationResult<Elsa3ConvertedDefinition> result)
    {
        Assert.False(result.Succeeded);
        var refusal = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.AmbiguousReference);
        Assert.Contains("one Elsa 3 variable", refusal.Message, StringComparison.Ordinal);
    }

    private static void AssertReadsLoop(Elsa3MigrationResult<Elsa3ConvertedDefinition> result, string loop, string variable)
    {
        var text = Input(Node(result.Value!.State, "read"), "text");
        Assert.Contains($"variables.{variable}", Source(text), StringComparison.Ordinal);
        Assert.Contains(loop, text.ToString(), StringComparison.Ordinal);
    }

    private static Elsa3Activity Read(string name) =>
        Activity("read", "Elsa.WriteLine", ("text", Expression("JavaScript", $"getVariable('{name}')")));

    private static Elsa3Activity Write(string id) => Activity(id, "Elsa.WriteLine", ("text", Literal("acme")));

    private static Elsa3Activity Loop(string id, Elsa3Activity body)
    {
        var loop = Activity(id, "Elsa.ParallelForEach", ("items", Items));
        loop.AdditionalProperties["body"] = Port(body);
        return loop;
    }

    private static Task<Elsa3MigrationResult<Elsa3ConvertedDefinition>> ConvertAsync(Elsa3Activity activity) =>
        ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", activity)));
}
