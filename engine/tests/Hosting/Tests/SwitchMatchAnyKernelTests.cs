using Elsa.Workflows.Engine.Serving;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>
/// #6726, spec 1208 FR-031 and spec 1233: the run half of the removed core's <c>SwitchMatchAnyTests</c> on the kernel
/// host (#6801). A Switch in <c>MatchAny</c> mode selects every matching case, or <c>Default</c> when none match; every
/// matching case with a body runs it once, a matching empty case still selects its label, and <c>MatchFirst</c> (the
/// default) keeps selecting the first match. The Switch sits in a Flowchart whose connections from each label set a
/// workflow output. These cases verify routing through the committed outputs. The stock Workbench restart test also
/// verifies the selected names in case order through run inspection (#6764).
/// </summary>
public sealed class SwitchMatchAnyKernelTests
{
    private const string MatchAny = "MatchAny";
    private const string MatchFirst = "MatchFirst";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Zero_cases_selects_Default_with_or_without_its_body(bool includeDefault)
    {
        var turn = await RunAsync(MatchAny, false, false, false, includeDefault: includeDefault, zeroCases: true);

        AssertSelected(turn, "Default");
        Assert.Equal(includeDefault, Ran(turn, "fallback"));
    }

    [Theory]
    [InlineData(true, true, true, new[] { "Approved", "Audit", "Notify" })]
    [InlineData(true, false, true, new[] { "Approved", "Notify" })]
    [InlineData(false, true, false, new[] { "Audit" })]
    public async Task MatchAny_selects_every_matching_case_in_case_order(bool approved, bool audit, bool notify, string[] expected)
    {
        var turn = await RunAsync(MatchAny, approved, audit, notify);

        AssertSelected(turn, expected);
        Assert.False(Ran(turn, "fallback"));
    }

    [Fact]
    public async Task MatchAny_with_no_match_runs_Default()
    {
        var turn = await RunAsync(MatchAny, false, false, false);

        AssertSelected(turn, "Default");
        Assert.True(Ran(turn, "fallback"));
    }

    [Fact]
    public async Task MatchFirst_still_selects_only_the_first_match()
    {
        var turn = await RunAsync(null, true, true, true);

        AssertSelected(turn, "Approved");
        Assert.False(Ran(turn, "fallback"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Every_matching_populated_case_runs_once_and_empty_matches_still_select(bool emptyFirst)
    {
        var bodies = new Dictionary<string, string> { ["b"] = "false-body", ["c"] = "notify-body" };
        if (!emptyFirst) bodies["a"] = "approved-body";

        var turn = await RunAsync(MatchAny, true, false, true, bodies);

        AssertSelected(turn, "Approved", "Notify");
        Assert.True(Ran(turn, "notify-body"));
        Assert.Equal(!emptyFirst, Ran(turn, "approved-body"));
        Assert.False(Ran(turn, "false-body"));
        Assert.False(Ran(turn, "fallback"));
        Assert.Single(Completions(turn, "switch"));
        Assert.Single(Completions(turn, "notify-body"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task No_matches_with_populated_cases_selects_only_optional_Default(bool includeDefault)
    {
        var turn = await RunAsync(MatchAny, false, false, false, new Dictionary<string, string> { ["a"] = "not-selected" }, includeDefault);

        AssertSelected(turn, "Default");
        Assert.False(Ran(turn, "not-selected"));
        Assert.Equal(includeDefault, Ran(turn, "fallback"));
    }

    // Spec 1208 FR-002b: in either mode every completion selects by name, the fallback included.
    [Theory]
    [InlineData(MatchAny, true, false, true, new[] { "Approved", "Notify" })]
    [InlineData(MatchAny, false, false, false, new[] { "Default" })]
    [InlineData(MatchFirst, true, true, true, new[] { "Approved" })]
    [InlineData(MatchFirst, false, false, false, new[] { "Default" })]
    public async Task Every_completion_selects_a_named_outcome(string mode, bool approved, bool audit, bool notify, string[] expected)
    {
        var turn = await RunAsync(mode, approved, audit, notify);

        AssertSelected(turn, expected);
    }

    // Spec 1233 FR-006 and spec 1208 Q4: the converter maps Done to every case label plus Default, so two selected cases
    // are two arrivals at one target; its default join runs it once, and the untaken case's target stays dead.
    [Fact]
    public async Task Two_matching_cases_connected_to_one_node_run_it_once()
    {
        var sw = SwitchNode(MatchAny, true, false, true, new Dictionary<string, string> { ["a"] = "approved-body", ["c"] = "notify-body" }, true, false);
        var flow = Node("flow", Types.Flowchart,
            structure: Structure("elsa.flowchart.structure", new
            {
                startNodeId = "switch",
                connections = new[] { "Approved", "Notify", "Default" }.Select(label => new { source = new { nodeId = "switch", port = label }, target = new { nodeId = "joined" } })
                    .Append(new { source = new { nodeId = "switch", port = "Audit" }, target = new { nodeId = "dead" } }).ToArray()
            }),
            slots: [Slot("Flowchart.Activities", [sw, WriteLine("joined", Literal("text", "j")), WriteLine("dead", Literal("text", "d"))])]);
        var turn = await NativeTurn.StartAsync(MapShipped(Executable(flow)));
        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        Assert.Single(Completions(turn, "joined"));
        Assert.False(Ran(turn, "dead"));
    }

    [Fact]
    public void Two_cases_with_one_label_are_refused()
    {
        var structure = Structure("elsa.switch.structure",
            new { cases = new[] { new { match = "a", conditionInputKey = "Case:1" }, new { match = "a", conditionInputKey = "Case:2" } } }, "2.0.0");

        var refused = Assert.Throws<NativeMappingRefusedException>(() => MapShipped(Executable(Node("switch", Types.Switch,
            [Literal("Case:1", true, "Boolean"), Literal("Case:2", true, "Boolean")], structure))));

        Assert.Contains("Switch case labels must be unique", refused.Message);
    }

    [Fact]
    public async Task Cases_with_an_empty_label_and_Done_start_their_shared_connection_once()
    {
        var @switch = Node("switch", Types.Switch, [Literal("first", true, "Boolean"), Literal("second", true, "Boolean")],
            Structure("elsa.switch.structure", new
            {
                cases = new[] { new { match = "", conditionInputKey = "first" }, new { match = "Done", conditionInputKey = "second" } },
                mode = "MatchAny"
            }, "2.0.0"));
        var flow = Node("flow", Types.Flowchart, structure: Structure("elsa.flowchart.structure", new
        {
            startNodeId = "switch",
            connections = new[] { new { source = new { nodeId = "switch", port = "" }, target = new { nodeId = "next" } } }
        }), slots: [Slot("Flowchart.Activities", [@switch, WriteLine("next", Literal("text", "n"))])]);

        Assert.Single(Completions(await NativeTurn.StartAsync(MapShipped(Executable(flow))), "next"));
    }

    [Fact]
    public void A_case_declares_its_trimmed_label_or_done() =>
        Assert.Equal(["Done", "a"], ActivityOutcomeProjection.ForStructure(
            Structure("elsa.switch.structure", new { cases = new[] { new { match = "" }, new { match = " a " } } }, "2.0.0")));

    private static readonly string[] Labels = ["Approved", "Audit", "Notify", "Default"];

    private static void AssertSelected(NativeTurn turn, params string[] expected)
    {
        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        var outputs = turn.Output as JsonObject ?? [];
        Assert.Equal(expected.Order(StringComparer.Ordinal), Labels.Where(outputs.ContainsKey).Order(StringComparer.Ordinal));
    }

    private static bool Ran(NativeTurn turn, string node) => Completions(turn, node).Any();

    private static IEnumerable<string> Completions(NativeTurn turn, string node) =>
        turn.Recorded.Where(entry => entry.ValueKind == System.Text.Json.JsonValueKind.String).Select(entry => entry.GetString()!)
            .Where(entry => entry.StartsWith("c:", StringComparison.Ordinal) && entry.EndsWith(":" + node, StringComparison.Ordinal));

    private static Task<NativeTurn> RunAsync(string? mode, bool approved, bool audit, bool notify,
        IReadOnlyDictionary<string, string>? bodies = null, bool includeDefault = true, bool zeroCases = false) =>
        NativeTurn.StartAsync(MapShipped(Executable(Routed(SwitchNode(mode, approved, audit, notify, bodies, includeDefault, zeroCases)))));

    // Three cases with Boolean conditions and a Default branch, as the publish compiler pins a Switch; a body is a WriteLine.
    private static ExecutableNode SwitchNode(string? mode, bool approved, bool audit, bool notify,
        IReadOnlyDictionary<string, string>? bodies, bool includeDefault, bool zeroCases)
    {
        bodies ??= new Dictionary<string, string>();
        var labels = new[] { ("Approved", "a", approved), ("Audit", "b", audit), ("Notify", "c", notify) }.Where(_ => !zeroCases).ToArray();
        var structure = Structure("elsa.switch.structure", new
        {
            cases = labels.Select(item => new { match = item.Item1, activity = bodies.GetValueOrDefault(item.Item2), conditionInputKey = $"Case:{item.Item2}:Condition" }).ToArray(),
            @default = includeDefault ? "fallback" : null,
            mode
        }, "2.0.0");
        var slots = labels.Where(item => bodies.ContainsKey(item.Item2))
            .Select(item => Slot($"Switch.Case[{item.Item1}]", WriteLine(bodies[item.Item2], Literal("text", item.Item1)))).ToList();
        if (includeDefault) slots.Add(Slot("Switch.Default", WriteLine("fallback", Literal("text", "fallback"))));
        return Node("switch", Types.Switch, [.. labels.Select(item => Literal($"Case:{item.Item2}:Condition", item.Item3, "Boolean"))], structure, [.. slots]);
    }

    // The Switch in a Flowchart: each label's connection sets an output named for it.
    private static ExecutableNode Routed(ExecutableNode @switch) => Node("flow", Types.Flowchart,
        structure: Structure("elsa.flowchart.structure", new
        {
            startNodeId = "switch",
            connections = Labels.Select(label => new { source = new { nodeId = "switch", port = label }, target = new { nodeId = "on-" + label } }).ToArray()
        }),
        slots: [Slot("Flowchart.Activities", [@switch, .. Labels.Select(label => SetOutput("on-" + label, label, Literal("value", true, "Boolean")))])]);
}
