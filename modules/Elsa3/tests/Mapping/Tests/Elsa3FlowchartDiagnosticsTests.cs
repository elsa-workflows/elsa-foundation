using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;
using static Elsa3.Mapping.Tests.Support.Elsa3FlowchartFixtures;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// Spec 239 User Stories 2 and 5: a flowchart shape Elsa 4 cannot express exactly fails with a stable code at the
/// offending node or connection (G-1); nothing throws, and nothing is dropped silently.
/// </summary>
public sealed class Elsa3FlowchartDiagnosticsTests
{
    public static TheoryData<string, string, string, string> Causes() => new()
    {
        // case, code, JSON path, node id
        { "conditional-wait-all", Elsa3ActivityDiagnosticCodes.GraphJoinUnsupported, "$.root.activities[5]", "join" },
        { "join-mode-expression", Elsa3ActivityDiagnosticCodes.GraphJoinUnsupported, "$.root.activities[3]", "join" },
        { "unknown-target", Elsa3ActivityDiagnosticCodes.GraphConnectionInvalid, "$.root.connections[0]", "a" },
        { "unsupported-port", Elsa3ActivityDiagnosticCodes.NoCounterpart, "$.root.connections[0]", "endpoint" },
        { "unmapped-port", Elsa3ActivityDiagnosticCodes.GraphOutcomeUnmapped, "$.root.connections[0]", "a" },
        { "join-reached-around-a-loop", Elsa3ActivityDiagnosticCodes.GraphLoopUnsupported, "$.root.connections[3]", "gate" },
        { "loop-entered-in-its-middle", Elsa3ActivityDiagnosticCodes.GraphLoopUnsupported, "$.root.connections[3]", "gate" },
        { "two-loopbacks-at-once", Elsa3ActivityDiagnosticCodes.GraphLoopUnsupported, "$.root.connections[2]", "call" },
        { "fork-branches-expression", Elsa3ActivityDiagnosticCodes.UnsupportedMode, "$.root.activities[0].branches", "fork" },
        { "start-into-two", Elsa3ActivityDiagnosticCodes.GraphStartAmbiguous, "$.root.activities[0]", "start" },
        { "connections-on-sequence", Elsa3ActivityDiagnosticCodes.GraphConnectionInvalid, "$.root.connections", "root" },
        { "start-trigger-with-inbound", Elsa3ActivityDiagnosticCodes.GraphStartTriggerMisplaced, "$.root.activities[2]", "second" },
        { "ambiguous-child-id", Elsa3ActivityDiagnosticCodes.GraphDuplicateNodeId, "$.root.activities[1]", "b" },
        { "duplicate-id-unconnected", Elsa3ActivityDiagnosticCodes.GraphDuplicateNodeId, "$.root.activities[1]", "dup" },
        { "fork-at-start", Elsa3ActivityDiagnosticCodes.GraphStartAmbiguous, "$.root.activities[0]", "fork" },
        { "loop-into-fork", Elsa3ActivityDiagnosticCodes.GraphLoopUnsupported, "$.root.connections[2]", "x" },
        { "loop-into-fork-behind-fork", Elsa3ActivityDiagnosticCodes.GraphLoopUnsupported, "$.root.connections[4]", "a" },
        { "two-loopbacks-at-once-through-forks", Elsa3ActivityDiagnosticCodes.GraphLoopUnsupported, "$.root.connections[3]", "fork" },
    };

    [Theory]
    [MemberData(nameof(Causes))]
    public async Task Each_unsupported_shape_returns_its_code_at_its_location(string @case, string code, string path, string nodeId)
    {
        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), Definition(@case));

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Equal(code, error.Code);
        Assert.Equal(path, error.Path);
        Assert.Equal(nodeId, error.Metadata["ActivityNodeId"]);
        Assert.False(string.IsNullOrWhiteSpace(error.Guidance));
    }

    [Fact]
    public async Task Computed_status_codes_keep_the_graph_refusal_and_name_the_unproven_member()
    {
        // #3281 adds a member refusal: a computed list may be cleared and change non-2xx Done routing. The existing
        // unmapped numeric connection remains a separate graph error rather than hiding either source location.
        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), Definition("expression-status-codes"));
        Assert.False(result.Succeeded);
        var errors = result.Diagnostics.Where(d => d.IsError).ToArray();
        Assert.Equal(2, errors.Length);
        Assert.Contains(errors, d => d.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract && d.Path == "$.root.activities[0].expectedStatusCodes");
        Assert.Contains(errors, d => d.Code == Elsa3ActivityDiagnosticCodes.GraphOutcomeUnmapped && d.Path == "$.root.connections[0]");
    }

    [Fact]
    public async Task A_connection_diagnostic_names_its_source_target_and_port()
    {
        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), Definition("unmapped-port"));

        var error = Assert.Single(result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Equal("a", error.Metadata["ActivityNodeId"]);
        Assert.Equal("b", error.Metadata["TargetNodeId"]);
        Assert.Equal("Oops", error.Metadata["Port"]);
        Assert.Equal("root", error.Metadata["FlowchartNodeId"]);
    }

    [Fact]
    public async Task A_loop_back_to_a_start_node_nothing_else_enters_converts()
    {
        var chart = Flowchart("root", Write("a"), Write("b"));
        chart.Connections = [Connect("a", "Done", "b"), Connect("b", "Done", "a")];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(["a:Done->b", "b:Done->a"], Connections(result.Value!.State.RootActivity!));
        Assert.Equal("a", StartNodeId(result.Value.State.RootActivity!));
    }

    /// <summary>
    /// Elsa 3 schedules the target of a loopback at once and counts only the other connections at a join, as Elsa 4 does, so a
    /// loop converts wherever it starts, with several ways back, inside another loop, or back into a join.
    /// </summary>
    [Fact]
    public async Task Loops_in_the_middle_of_a_flowchart_convert()
    {
        var chart = Flowchart("root", Write("start"), Activity("join", "Elsa.FlowJoin"), Write("head"), Decision("first"), Decision("second"), Write("end"));
        chart.Connections = [Connect("start", "Done", "join"), Connect("join", "Done", "head"), Connect("head", "Done", "first"),
            Connect("first", "True", "first"), Connect("first", "False", "second"),
            Connect("second", "True", "join"), Connect("second", "False", "end"), Connect("end", "Done", "head")];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(["start:Done->head", "head:Done->first", "first:True->first", "first:False->second", "second:True->head", "second:False->end", "end:Done->head"],
            Connections(result.Value!.State.RootActivity!));
        Assert.Equal("start", StartNodeId(result.Value.State.RootActivity!));
    }

    [Fact]
    public async Task A_fork_port_outside_its_branches_is_removed_with_a_warning()
    {
        var fork = Activity("fork", "Elsa.FlowFork", ("branches", Expression("Object", "[\"left\"]", "String[]")));
        var chart = Flowchart("root", Write("first"), fork, Write("left"), Write("right"));
        chart.Connections = [Connect("first", "Done", "fork"), Connect("fork", "left", "left"), Connect("fork", "right", "right")];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(["first:Done->left"], Connections(result.Value!.State.RootActivity!));
        var warning = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code != "ELS3-NULL-POLICIES");
        Assert.Equal(Elsa3ActivityDiagnosticCodes.DeadConnectionRemoved, warning.Code);
        Assert.Equal("$.root.connections[2]", warning.Path);
    }

    [Fact]
    public async Task A_switch_connection_on_default_in_lower_case_is_removed_as_dead()
    {
        // #6307: Elsa 3.6.3's Flowchart matched ports ordinally, so a 'default' connection never followed the 'Default' case.
        var chart = Flowchart("root", CaseSwitch(), Write("fallback"), Write("big"));
        chart.Connections = [Connect("switch", "default", "fallback"), Connect("switch", "big", "big")];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(["switch:big->big"], Connections(result.Value!.State.RootActivity!));
        var warning = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.DeadConnectionRemoved);
        Assert.Equal("$.root.connections[0]", warning.Path);
        Assert.Contains("'Default'", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.GraphOutcomeUnmapped);
    }

    [Theory]
    [InlineData("Elsa.WriteLine", new[] { "Done", "done" })]
    [InlineData("Elsa.WriteLine", new[] { "done", "Done" })]
    [InlineData("Elsa.HttpEndpoint", new[] { "done", "Done" })]
    public async Task A_connection_on_done_in_lower_case_is_removed_as_dead(string type, string[] ports)
    {
        // #6415: both kinds of activity completed with Elsa 3's default outcome 'Done'.
        var source = type == "Elsa.WriteLine" ? Write("source") : Activity("source", type, ("path", Literal("orders")));
        var chart = Flowchart("root", source, Write("exact"), Write("dead"));
        chart.Connections = ports.Select(port => Connect("source", port, port == "Done" ? "exact" : "dead")).ToList();

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(["source:Done->exact"], Connections(result.Value!.State.RootActivity!));
        var warning = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.DeadConnectionRemoved);
        Assert.Equal($"$.root.connections[{Array.IndexOf(ports, "done")}]", warning.Path);
        Assert.Contains("completes with 'Done'", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_switch_connection_on_Default_still_follows_the_default_case()
    {
        var chart = Flowchart("root", CaseSwitch(), Write("fallback"), Write("big"));
        chart.Connections = [Connect("switch", "Default", "fallback"), Connect("switch", "big", "big")];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(["switch:Default->fallback", "switch:big->big"], Connections(result.Value!.State.RootActivity!));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.DeadConnectionRemoved);
    }

    [Fact]
    public async Task A_case_variant_connection_into_a_WaitAll_join_is_refused()
    {
        // Dropping it would let the join run where Elsa 3 kept waiting on that connection.
        var join = Activity("join", "Elsa.FlowJoin", ("mode", Literal("WaitAll")));
        var chart = Flowchart("root", CaseSwitch(), join, Write("after"));
        chart.Connections = [Connect("switch", "default", "join"), Connect("switch", "big", "join"), Connect("join", "Done", "after")];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.GraphOutcomeUnmapped);
        Assert.Equal("$.root.connections[0]", error.Path);
        Assert.Contains("into join 'join', which waits for all its connections", error.Message, StringComparison.Ordinal);
        Assert.Contains("'Default'", error.Guidance, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.DeadConnectionRemoved);
    }

    [Fact]
    public async Task A_dropped_case_variant_connection_still_counts_as_inbound_for_the_start()
    {
        // Elsa 3 starts at the first child no connection leads into, so 'fallback' (listed first) is not the start.
        var chart = Flowchart("root", Write("fallback"), CaseSwitch(), Write("big"));
        chart.Connections = [Connect("switch", "default", "fallback"), Connect("switch", "big", "big")];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal("switch", StartNodeId(result.Value!.State.RootActivity!));
    }

    [Fact]
    public async Task A_case_variant_of_a_possible_outcome_is_not_declared_dead()
    {
        // A script may complete with any name at run time, so 'approved' may have fired in Elsa 3: the refusal stands.
        var script = Activity("script", "Elsa.RunJavaScript",
            ("script", Literal("setOutcome('approved')")),
            ("possibleOutcomes", System.Text.Json.JsonSerializer.SerializeToElement(new { typeName = "String[]", expression = new { type = "Object", value = "[\"Approved\"]" } })));
        var chart = Flowchart("root", script, Write("next"));
        chart.Connections = [Connect("script", "approved", "next")];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.GraphOutcomeUnmapped);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.DeadConnectionRemoved);
    }

    [Fact]
    public async Task A_case_variant_of_an_Elsa_4_rename_is_not_named_as_an_Elsa_3_outcome()
    {
        // Elsa 3's If completes with Done, which Elsa 4 splits into True and False: 'true' is no case variant of an
        // outcome Elsa 3 had, so the existing refusal stands instead of a warning that points at 'True'.
        var chart = Flowchart("root", Activity("if", "Elsa.If", ("condition", Literal("true", "Boolean"))), Write("next"));
        chart.Connections = [Connect("if", "true", "next")];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.GraphOutcomeUnmapped);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.DeadConnectionRemoved);
    }

    [Theory]
    [InlineData("big", "switch:big->big")]
    [InlineData("Big", null)]
    public async Task A_case_variant_of_a_FlowSwitch_label_is_dead(string port, string? expected)
    {
        // 3.6.3's FlowSwitch completes with the matching case labels, so a 'Big' connection on a case labelled 'big' never ran.
        var chart = Flowchart("root", CaseSwitch(), Write("big"));
        chart.Connections = [Connect("switch", port, "big")];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(expected is null ? [] : [expected], Connections(result.Value!.State.RootActivity!));
    }

    [Fact]
    public async Task An_Elsa_4_only_outcome_is_not_named_as_an_Elsa_3_outcome()
    {
        // Elsa 4's Switch also emits Break, which Elsa 3's FlowSwitch never did: 'break' keeps the existing refusal.
        var chart = Flowchart("root", CaseSwitch(), Write("next"));
        chart.Connections = [Connect("switch", "break", "next")];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.GraphOutcomeUnmapped);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.DeadConnectionRemoved);
    }

    [Fact]
    public async Task A_connection_dropped_from_a_terminal_still_counts_as_inbound_for_the_start()
    {
        // 'x' is listed first but End leads into it, so Elsa 3 starts at 'first'.
        var chart = Flowchart("root", Write("x"), Write("first"), Activity("end", "Elsa.End"));
        chart.Connections = [Connect("first", "Done", "end"), Connect("end", "Done", "x")];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal("first", StartNodeId(result.Value!.State.RootActivity!));
    }

    private static Elsa3Activity CaseSwitch()
    {
        var flowSwitch = Activity("switch", "Elsa.FlowSwitch");
        flowSwitch.AdditionalProperties["cases"] = System.Text.Json.JsonSerializer.SerializeToElement(new object[]
        {
            new { label = "big", condition = new { typeName = "Boolean", expression = new { type = "JavaScript", value = "1 > 0" } } }
        });
        return flowSwitch;
    }

    [Fact]
    public async Task A_fork_straight_into_a_join_collapses_to_one_connection()
    {
        var fork = Activity("fork", "Elsa.FlowFork", ("branches", Expression("Object", "[\"b1\",\"b2\"]", "String[]")));
        var join = Activity("join", "Elsa.FlowJoin", ("mode", Literal("WaitAllActive")));
        var chart = Flowchart("root", Write("first"), fork, join, Write("after"));
        chart.Connections =
        [
            Connect("first", "Done", "fork"), Connect("fork", "b1", "join"), Connect("fork", "b2", "join"), Connect("join", "Done", "after")
        ];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(["first", "after"], Children(result.Value!.State.RootActivity!));
        Assert.Equal(["first:Done->after"], Connections(result.Value.State.RootActivity!));
    }

    [Fact]
    public async Task Several_causes_are_all_reported_in_path_order()
    {
        var chart = Flowchart("root", Write("a"), Write("b"));
        chart.Connections = [Connect("a", "Oops", "b"), Connect("a", "Done", "missing")];

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(chart));

        Assert.False(result.Succeeded);
        Assert.Equal(
            [
                ("$.root.connections[0]", Elsa3ActivityDiagnosticCodes.GraphOutcomeUnmapped),
                ("$.root.connections[1]", Elsa3ActivityDiagnosticCodes.GraphConnectionInvalid)
            ],
            result.Diagnostics.Where(diagnostic => diagnostic.Code != "ELS3-NULL-POLICIES").Select(diagnostic => (diagnostic.Path!, diagnostic.Code)));
    }

    private static Elsa3WorkflowDefinition Definition(string @case)
    {
        switch (@case)
        {
            case "conditional-wait-all":
                return Load("conditional-wait-all");
        }

        Elsa3Activity chart;
        switch (@case)
        {
            case "join-mode-expression":
                chart = Flowchart("root", Write("a"), Write("b"), Write("c"),
                    Activity("join", "Elsa.FlowJoin", ("mode", Expression("JavaScript", "pickMode()"))), Write("after"));
                chart.Connections = [Connect("a", "Done", "join"), Connect("b", "Done", "join"), Connect("join", "Done", "after")];
                break;
            case "unknown-target":
                chart = Flowchart("root", Write("a"));
                chart.Connections = [Connect("a", "Done", "missing")];
                break;
            case "unsupported-port":
                chart = Flowchart("root", Activity("endpoint", "Elsa.HttpEndpoint", ("path", Literal("/upload"))), Write("tooLarge"));
                chart.Connections = [Connect("endpoint", "File too large", "tooLarge")];
                break;
            case "unmapped-port":
                chart = Flowchart("root", Write("a"), Write("b"));
                chart.Connections = [Connect("a", "Oops", "b")];
                break;
            case "expression-status-codes":
                chart = Flowchart("root",
                    Activity("call", "Elsa.FlowSendHttpRequest",
                        ("url", Literal("https://example.org")),
                        ("expectedStatusCodes", Expression("JavaScript", "codes()", "Int32[]"))),
                    Write("ok"));
                chart.Connections = [Connect("call", "200", "ok")];
                break;
            case "join-reached-around-a-loop":
                chart = Flowchart("root", Decision("start"), Write("head"), Decision("gate"), Write("end"));
                chart.Connections = [Connect("start", "True", "head"), Connect("start", "False", "end"), Connect("head", "Done", "gate"),
                    Connect("gate", "True", "head"), Connect("gate", "False", "end")];
                break;
            case "loop-entered-in-its-middle":
                chart = Flowchart("root", Decision("start"), Write("head"), Decision("gate"));
                chart.Connections = [Connect("start", "True", "head"), Connect("start", "False", "gate"), Connect("head", "Done", "gate"),
                    Connect("gate", "True", "head")];
                break;
            case "two-loopbacks-at-once":
                chart = Flowchart("root", Write("start"), Activity("call", "Elsa.FlowSendHttpRequest",
                    ("url", Literal("https://example.org")), ("expectedStatusCodes", Expression("Object", "[404]", "Int32[]"))));
                chart.Connections = [Connect("start", "Done", "call"), Connect("call", "404", "call"), Connect("call", "Done", "call")];
                break;
            case "fork-branches-expression":
                chart = Flowchart("root", Activity("fork", "Elsa.FlowFork", ("branches", Expression("JavaScript", "branches()", "String[]"))), Write("a"));
                chart.Connections = [Connect("fork", "x", "a")];
                break;
            case "start-into-two":
                chart = Flowchart("root", Activity("start", "Elsa.Start"), Write("a"), Write("b"));
                chart.Connections = [Connect("start", "Done", "a"), Connect("start", "Done", "b")];
                break;
            case "connections-on-sequence":
                chart = Sequence("root", Write("a"), Write("b"));
                chart.Connections = [Connect("a", "Done", "b")];
                break;
            case "ambiguous-child-id":
            {
                // 'b' reuses 'a's Elsa 3 id, so a connection naming 'a' cannot say which one it means.
                var shadow = Write("b");
                shadow.Id = "a";
                chart = Flowchart("root", Write("a"), shadow, Write("c"));
                chart.Connections = [Connect("a", "Done", "c")];
                break;
            }
            case "duplicate-id-unconnected":
                // Two activities with one id and no connection naming it would still give two Elsa 4 nodes one id.
                chart = Flowchart("root", Write("dup"), Write("dup"));
                break;
            case "fork-at-start":
                chart = Flowchart("root", Activity("fork", "Elsa.FlowFork", ("branches", Expression("Object", "[\"l\",\"r\"]", "String[]"))), Write("left"), Write("right"));
                chart.Connections = [Connect("fork", "l", "left"), Connect("fork", "r", "right")];
                break;
            case "loop-into-fork":
                chart = Flowchart("root", Write("a"), Activity("fork", "Elsa.FlowFork", ("branches", Expression("Object", "[\"b\",\"c\"]", "String[]"))), Write("x"), Write("y"));
                chart.Connections = [Connect("a", "Done", "fork"), Connect("fork", "b", "x"), Connect("x", "Done", "fork"), Connect("fork", "c", "y")];
                break;
            case "loop-into-fork-behind-fork":
                chart = Flowchart("root", Write("start"), Activity("outer", "Elsa.FlowFork"), Activity("inner", "Elsa.FlowFork"), Write("a"), Write("b"));
                chart.Connections = [Connect("start", "Done", "outer"), Connect("outer", "Done", "inner"), Connect("inner", "Done", "a"),
                    Connect("inner", "Done", "b"), Connect("a", "Done", "outer")];
                break;
            case "two-loopbacks-at-once-through-forks":
                chart = Flowchart("root", Write("start"), Write("a"), Activity("fork", "Elsa.FlowFork"));
                chart.Connections = [Connect("start", "Done", "a"), Connect("a", "Done", "a"), Connect("a", "Done", "fork"), Connect("fork", "Done", "a")];
                break;
            case "start-trigger-with-inbound":
                // Spec 238 D8: a run started by 'second' cannot begin there, because 'a' leads into it.
                chart = Flowchart("root", StartTrigger("first"), Write("a"), StartTrigger("second"));
                chart.Connections = [Connect("first", "Done", "a"), Connect("a", "Done", "second")];
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(@case), @case, null);
        }

        return ConversionServices.Definition(chart);
    }

    internal static Elsa3Activity Flowchart(string nodeId, params Elsa3Activity[] children)
    {
        var flowchart = Activity(nodeId, "Elsa.Flowchart");
        flowchart.Activities = children.ToList();
        return flowchart;
    }

    private static Elsa3Activity StartTrigger(string nodeId)
    {
        var endpoint = Activity(nodeId, "Elsa.HttpEndpoint", ("path", Literal($"/{nodeId}")));
        endpoint.CustomProperties = new Elsa3ActivityCustomProperties { CanStartWorkflow = true };
        return endpoint;
    }

    internal static Elsa3Activity Decision(string nodeId) => Activity(nodeId, "Elsa.FlowDecision", ("condition", Expression("JavaScript", "true", "Boolean")));

    internal static Elsa3Activity Write(string nodeId) => Activity(nodeId, "Elsa.WriteLine", ("text", Literal(nodeId)));

    internal static Elsa3Connection Connect(string source, string port, string target) =>
        new() { Source = new Elsa3Endpoint { Activity = source, Port = port }, Target = new Elsa3Endpoint { Activity = target, Port = "In" } };
}
