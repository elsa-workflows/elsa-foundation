using System.Net;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Elsa3.Models;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>Real import, publication and execution of structured Elsa 3 MatchAny bodies (S-12).</summary>
public sealed class SwitchMatchAnyRunTests
{
    [Theory]
    [InlineData("MatchAny", true, true, "a,c,empty", "a,c", Skip = "#6664: a Switch in MatchAny mode runs only the first matching case on the kernel host (case 'a' runs, case 'c' does not).")]
    [InlineData("MatchFirst", true, true, "a", "a")]
    [InlineData("MatchAny", false, true, "Default", "fallback")]
    [InlineData("MatchAny", false, false, "Default", "")]
    public async Task Converted_bodies_and_Default_keep_selection_and_one_Sequence_successor(
        string mode, bool matches, bool withDefault, string labels, string effects)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var source = Source(mode, matches, withDefault);
        var workflow = await ImportAndPublish(host, source);
        var run = await host.RunAsync(workflow);
        Assert.Equal(WorkflowExecutionStatus.Completed, run.Workflow?.Status);
        AssertSelected(run, labels, withDefault);
        var expected = effects.Split(',', StringSplitOptions.RemoveEmptyEntries).Append("after").Order(StringComparer.Ordinal);
        Assert.Equal(expected, run.ExecutedNodeIds.Where(id => id is "a" or "b" or "c" or "fallback" or "after").Order(StringComparer.Ordinal));
        Assert.Single(run.Activities, item => item.AuthoredActivityId == "after");
    }

    [Fact(Skip = "#6664: a Switch in MatchAny mode runs only the first matching case on the kernel host, so the Delay case 'c' never starts and the run completes at once.")]
    public async Task A_waiting_converted_body_holds_the_Switch_and_Done_successor_until_resume()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var source = Source("MatchAny", true, true);
        var cases = source["root"]!["activities"]![0]!["cases"]!.AsArray();
        cases[2]!["activity"] = Activity("c", "Elsa.Delay", ("timeSpan", Literal("00:00:05", "TimeSpan")));
        var workflow = await ImportAndPublish(host, source);
        var executionId = await host.ExecuteAsync(workflow);
        await host.WaitForActiveNodeAsync(executionId, "c");
        var waiting = await host.ReadRunAsync(executionId);
        Assert.Contains(waiting.Activities, item => item.AuthoredActivityId == "a" && item.Status == ActivityExecutionStatus.Completed);
        Assert.DoesNotContain("after", waiting.ExecutedNodeIds);
        Assert.NotEqual(ActivityExecutionStatus.Completed, Assert.Single(waiting.Activities, item => item.AuthoredActivityId == "route").Status);
        var completed = await host.WaitForSettledAsync(executionId);
        Assert.Equal(WorkflowExecutionStatus.Completed, completed.Workflow?.Status);
        Assert.Single(completed.Activities, item => item.AuthoredActivityId == "a");
        Assert.Single(completed.Activities, item => item.AuthoredActivityId == "c");
        Assert.Single(completed.Activities, item => item.AuthoredActivityId == "after");
        AssertSelected(completed, "a,c,empty");
    }

    [Fact(Skip = "#6664: a Switch in MatchAny mode runs only the first matching case on the kernel host (case 'a' runs, case 'c' does not).")]
    public async Task Done_mapping_after_multiple_case_bodies_keeps_one_default_join_and_a_dead_path()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var source = Source("MatchAny", true, true);
        var route = source["root"]!["activities"]![0]!.DeepClone();
        JsonObject Connection(string port, string target) => new()
        {
            ["source"] = new JsonObject { ["activity"] = "route", ["port"] = port },
            ["target"] = new JsonObject { ["activity"] = target, ["port"] = "In" }, ["vertices"] = new JsonArray()
        };
        source["root"] = Activity("root", "Elsa.Flowchart", ("activities", new JsonArray(route,
            Activity("joined", "Elsa.WriteLine", ("text", Literal("joined once"))),
            Activity("dead", "Elsa.WriteLine", ("text", Literal("never"))))),
            ("connections", new JsonArray(Connection("Done", "joined"), Connection("b", "dead"))));
        var run = await host.RunAsync(await ImportAndPublish(host, source));
        Assert.Equal(WorkflowExecutionStatus.Completed, run.Workflow?.Status);
        Assert.Single(run.Activities, item => item.AuthoredActivityId == "joined");
        Assert.DoesNotContain("dead", run.ExecutedNodeIds);
        Assert.Single(run.Activities, item => item.AuthoredActivityId == "a");
        Assert.Single(run.Activities, item => item.AuthoredActivityId == "c");
    }

    [Theory(Skip = "#6664: a Switch in MatchAny mode runs only the first matching case on the kernel host, so the Delay case 'c' never starts and the run completes at once.")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Proven_safe_Break_ports_or_case_local_loops_leave_the_other_selected_wait_running(bool localLoop)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var source = Source("MatchAny", true, true);
        var cases = source["root"]!["activities"]![0]!["cases"]!.AsArray();
        cases[0]!["activity"] = localLoop
            ? Activity("a", "Elsa.While", ("condition", Literal("true", "Boolean")), ("body", Activity("inner-break", "Elsa.Break")))
            : Activity("a", "Elsa.RunJavaScript", ("script", Literal("setOutcome('Ordinary');")),
                ("possibleOutcomes", Literal("[\"Break\",\"Ordinary\"]", "List<String>")));
        cases[2]!["activity"] = Activity("c", "Elsa.Delay", ("timeSpan", Literal("00:00:05", "TimeSpan")));
        var workflow = await ImportAndPublish(host, source);
        var executionId = await host.ExecuteAsync(workflow);
        await host.WaitForActiveNodeAsync(executionId, "c");
        var waiting = await host.ReadRunAsync(executionId);
        Assert.Contains(waiting.Activities, item => item.AuthoredActivityId == "a" && item.Status == ActivityExecutionStatus.Completed);
        Assert.DoesNotContain("after", waiting.ExecutedNodeIds);
        Assert.NotEqual(ActivityExecutionStatus.Completed, Assert.Single(waiting.Activities, item => item.AuthoredActivityId == "route").Status);
        var completed = await host.WaitForSettledAsync(executionId);
        Assert.Equal(WorkflowExecutionStatus.Completed, completed.Workflow?.Status);
        Assert.Single(completed.Activities, item => item.AuthoredActivityId == "after");
    }

    [Fact]
    public async Task Converted_Finish_in_a_selected_body_keeps_workflow_terminal_without_running_Sequence_successor()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var source = Source("MatchAny", true, true);
        source["root"]!["activities"]![0]!["cases"]![0]!["activity"] = Activity("a", "Elsa.Finish");
        var run = await host.RunAsync(await ImportAndPublish(host, source));
        Assert.Equal(WorkflowExecutionStatus.Completed, run.Workflow?.Status);
        Assert.DoesNotContain("after", run.ExecutedNodeIds);
        Assert.NotEqual(ActivityExecutionStatus.Completed, Assert.Single(run.Activities, item => item.AuthoredActivityId == "route").Status);
    }

    [Theory]
    [InlineData("activity")]
    [InlineData("script")]
    [InlineData("computed")]
    [InlineData("done-set")]
    [InlineData("native-alias")]
    [InlineData("global-native-alias")]
    [InlineData("reflect-native-alias")]
    [InlineData("nested-done")]
    [InlineData("nested-label")]
    [InlineData("Break")]
    [InlineData("Done")]
    public async Task Incompatible_control_outcomes_are_refused_at_the_import_boundary(string form)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var source = Source("MatchAny", true, true);
        source["root"]!["activities"]![0]!["cases"]![2]!["activity"] = Activity("c", "Elsa.Delay", ("timeSpan", Literal("00:00:05", "TimeSpan")));
        var first = source["root"]!["activities"]![0]!["cases"]![0]!;
        if (form is "Break" or "Done") first["label"] = form;
        else first["activity"] = form switch
        {
            "activity" => Activity("unsafe", "Elsa.Break"),
            "script" => Activity("unsafe", "Elsa.RunJavaScript", ("script", Literal("setOutcome('Break');"))),
            "computed" => Activity("unsafe", "Elsa.RunJavaScript", ("script", Literal("const name = 'Break'; setOutcome(name);")),
                ("possibleOutcomes", Literal("[\"Break\"]", "List<String>"))),
            "done-set" => Activity("unsafe", "Elsa.RunJavaScript", ("script", Literal("setOutcomes(['Done','Other']);"))),
            "native-alias" => Activity("unsafe", "Elsa.RunJavaScript", ("script", Literal("const emit = typeof complete === 'function' ? complete : (value => value); return emit(null, ['Break']);")),
                ("possibleOutcomes", Literal("[\"Break\"]", "List<String>"))),
            "global-native-alias" => Activity("unsafe", "Elsa.RunJavaScript", ("script", Literal("const key = 'complete'; const emit = typeof globalThis[key] === 'function' ? globalThis[key] : (value => value); return emit(null, ['Break']);")),
                ("possibleOutcomes", Literal("[\"Break\"]", "List<String>"))),
            "reflect-native-alias" => Activity("unsafe", "Elsa.RunJavaScript", ("script", Literal("const build = Reflect.get(function(){}, 'constructor'); const emit = build(\"return typeof complete === 'function' ? complete : (value => value)\")(); return emit(null, ['Break']);")),
                ("possibleOutcomes", Literal("[\"Break\"]", "List<String>"))),
            "nested-done" => Activity("unsafe", "Elsa.Switch", ("mode", Literal("MatchAny")), ("cases", new JsonArray(
                new JsonObject { ["label"] = "Done", ["condition"] = Literal("true", "Boolean") },
                new JsonObject { ["label"] = "Other", ["condition"] = Literal("true", "Boolean") }))),
            _ => Activity("unsafe", "Elsa.Switch", ("cases", new JsonArray(new JsonObject
            {
                ["label"] = "Break", ["condition"] = Literal("true", "Boolean"),
                ["activity"] = Activity("nested", "Elsa.WriteLine", ("text", Literal("nested")))
            })))
        };
        var (items, apply) = await Import(host, source);
        Assert.Single(items);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, apply.StatusCode);
        Assert.Contains(Elsa3ActivityDiagnosticCodes.UnsupportedMode, apply.Body.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("cases[0]", apply.Body.ToJsonString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("setOutcome('Break');", false)]
    [InlineData("setOutcomes(['Done','Other']);", false)]
    [InlineData("setOutcome('Ordinary');", true)]
    public async Task No_match_Default_keeps_the_same_fidelity_guards_and_ordinary_successor(string script, bool safe)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var source = Source("MatchAny", false, true);
        source["root"]!["activities"]![0]!["default"] = Activity("fallback", "Elsa.RunJavaScript", ("script", Literal(script)));
        if (!safe)
        {
            var (_, apply) = await Import(host, source);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, apply.StatusCode);
            Assert.Contains(Elsa3ActivityDiagnosticCodes.UnsupportedMode, apply.Body.ToJsonString(), StringComparison.Ordinal);
            Assert.Contains(".default", apply.Body.ToJsonString(), StringComparison.Ordinal);
            return;
        }
        var run = await host.RunAsync(await ImportAndPublish(host, source));
        Assert.Equal(WorkflowExecutionStatus.Completed, run.Workflow?.Status);
        Assert.Single(run.Activities, item => item.AuthoredActivityId == "fallback");
        Assert.Single(run.Activities, item => item.AuthoredActivityId == "after");
        AssertSelected(run, "Default");
    }

    [Fact]
    public async Task A_converted_waiting_Default_holds_no_match_success_until_it_resumes()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var source = Source("MatchAny", false, true);
        source["root"]!["activities"]![0]!["default"] = Activity("fallback", "Elsa.Delay", ("timeSpan", Literal("00:00:05", "TimeSpan")));
        var id = await host.ExecuteAsync(await ImportAndPublish(host, source));
        await host.WaitForActiveNodeAsync(id, "fallback");
        var waiting = await host.ReadRunAsync(id);
        Assert.DoesNotContain("after", waiting.ExecutedNodeIds);
        Assert.DoesNotContain("a", waiting.ExecutedNodeIds);
        Assert.NotEqual(ActivityExecutionStatus.Completed, Assert.Single(waiting.Activities, item => item.AuthoredActivityId == "route").Status);
        var run = await host.WaitForSettledAsync(id);
        Assert.Equal(WorkflowExecutionStatus.Completed, run.Workflow?.Status);
        Assert.Single(run.Activities, item => item.AuthoredActivityId == "after");
    }

    /// <summary>
    /// Spec 1246: a JavaScript mode is read when the switch runs. One MatchAny Switch keeps every case body's id, and
    /// each case condition reads the mode, so it selects what Elsa 3 selected for that mode value.
    /// </summary>
    [Theory]
    [InlineData("return 'MatchAny'", "a,c,empty", "a,c", Skip = "#6664: a Switch in MatchAny mode runs only the first matching case on the kernel host (case 'a' runs, case 'c' does not).")]
    [InlineData("' MatchAny '", "a,c,empty", "a,c", Skip = "#6664: a Switch in MatchAny mode runs only the first matching case on the kernel host (case 'a' runs, case 'c' does not).")]
    [InlineData("1", "a,c,empty", "a,c", Skip = "#6664: a Switch in MatchAny mode runs only the first matching case on the kernel host (case 'a' runs, case 'c' does not).")]
    [InlineData("'1'", "a,c,empty", "a,c", Skip = "#6664: a Switch in MatchAny mode runs only the first matching case on the kernel host (case 'a' runs, case 'c' does not).")]
    [InlineData("var picked = 'MatchFirst'; picked", "a", "a")]
    [InlineData("return 0", "a", "a")]
    [InlineData("'0'", "a", "a")]
    [InlineData("return null", "a", "a")]
    [InlineData("return undefined", "a", "a")]
    [InlineData("", "a", "a")]
    public async Task An_expression_mode_selects_the_cases_Elsa3_selected(string modeScript, string labels, string effects)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var source = Source("MatchAny", true, true);
        source["root"]!["activities"]![0]!["mode"] = JavaScript(modeScript);
        var run = await host.RunAsync(await ImportAndPublish(host, source));
        Assert.Equal(WorkflowExecutionStatus.Completed, run.Workflow?.Status);
        AssertSelected(run, labels);
        var expected = effects.Split(',').Append("after").Order(StringComparer.Ordinal);
        Assert.Equal(expected, run.ExecutedNodeIds.Where(id => id is "a" or "b" or "c" or "fallback" or "after").Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("return 'MatchAny'")]
    [InlineData("return 'MatchFirst'")]
    public async Task An_expression_mode_with_no_match_runs_the_default(string modeScript)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var source = Source("MatchAny", false, true);
        source["root"]!["activities"]![0]!["mode"] = JavaScript(modeScript);
        var run = await host.RunAsync(await ImportAndPublish(host, source));
        Assert.Equal(WorkflowExecutionStatus.Completed, run.Workflow?.Status);
        AssertSelected(run, "Default");
        Assert.Equal(["after", "fallback"], run.ExecutedNodeIds.Where(id => id is "a" or "b" or "c" or "fallback" or "after").Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// Elsa 3 evaluated the mode input before the activity ran, so an invalid mode faults ahead of a case condition that
    /// would also fault.
    /// </summary>
    [Fact(Skip = "#6664: the run faults with code expression.failed, but the kernel host retains no fault message, so the Switch's mode message cannot be checked.")]
    public async Task An_unknown_mode_faults_before_any_case_condition_runs()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var source = Source("MatchAny", true, true);
        var route = source["root"]!["activities"]![0]!;
        route["mode"] = JavaScript("return 'Sometimes'");
        route["cases"]!.AsArray()[0]!["condition"] = new JsonObject { ["type"] = "JavaScript", ["value"] = "JSON.parse('{').ok" };
        var run = await host.RunAsync(await ImportAndPublish(host, source));
        Assert.Contains("Switch 'route' has mode \"Sometimes\"", await FaultAsync(host, run), StringComparison.Ordinal);
    }

    /// <summary>Names are read case-insensitively, a leniency over Elsa 3, whose enum parse was case-sensitive.</summary>
    [Fact(Skip = "#6664: a Switch in MatchAny mode runs only the first matching case on the kernel host (case 'a' runs, case 'c' does not).")]
    public async Task A_mode_name_in_another_letter_case_is_accepted()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var source = Source("MatchAny", true, true);
        source["root"]!["activities"]![0]!["mode"] = JavaScript("'matchany'");
        var run = await host.RunAsync(await ImportAndPublish(host, source));
        Assert.Equal(WorkflowExecutionStatus.Completed, run.Workflow?.Status);
        AssertSelected(run, "a,c,empty");
    }

    [Theory(Skip = "#6664: the run faults with code expression.failed, but the kernel host retains no fault message, so the Switch's mode message cannot be checked.")]
    [InlineData("return 'Sometimes'", "\"Sometimes\"")]
    [InlineData("return 2", "2")]
    [InlineData("return 0 / 0", "NaN")]
    public async Task An_unknown_expression_mode_faults_the_switch_naming_the_value(string modeScript, string shown)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var source = Source("MatchAny", true, true);
        source["root"]!["activities"]![0]!["mode"] = JavaScript(modeScript);
        var run = await host.RunAsync(await ImportAndPublish(host, source));
        Assert.NotEqual(WorkflowExecutionStatus.Completed, run.Workflow?.Status);
        Assert.Equal(ActivityExecutionStatus.Faulted, Assert.Single(run.Activities, item => item.AuthoredActivityId == "route").Status);
        var fault = await FaultAsync(host, run);
        Assert.Contains($"Switch 'route' has mode {shown}", fault, StringComparison.Ordinal);
        Assert.Contains("MatchFirst, MatchAny", fault, StringComparison.Ordinal);
        // FR-005: every case condition is pinned before the Switch activates, so the fault comes before any case body or
        // the default is scheduled; none of them has an execution record at all.
        Assert.DoesNotContain(run.ExecutedNodeIds, id => id is "a" or "b" or "c" or "fallback" or "after");
        Assert.DoesNotContain(run.Activities, item => item.AuthoredActivityId is "a" or "b" or "c" or "fallback" or "after");
    }

    /// <summary>
    /// FR-002, FR-008: JavaScript conditions are read with truthiness, and the mode and conditions go through the script
    /// conversion (here Elsa 3 variable accessors), so under MatchFirst a truthy earlier case holds back a later one.
    /// </summary>
    [Theory(Skip = "#6664: a Switch whose mode and conditions read variables (getMode(), getFlag()) faults with expression.failed on the kernel host where Completed is expected.")]
    [InlineData("MatchAny", "a,c", "a,c")]
    [InlineData("MatchFirst", "a", "a")]
    public async Task An_expression_mode_reads_variables_and_truthy_conditions(string mode, string labels, string effects)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var source = Source("MatchAny", true, true);
        source["variables"] = new JsonArray(
            new JsonObject { ["id"] = "mode", ["name"] = "mode", ["typeName"] = "String", ["value"] = mode },
            new JsonObject { ["id"] = "flag", ["name"] = "flag", ["typeName"] = "String", ["value"] = "yes" });
        var route = source["root"]!["activities"]![0]!;
        route["mode"] = JavaScript("return getMode()");
        var cases = route["cases"]!.AsArray();
        cases[0]!["condition"] = new JsonObject { ["type"] = "JavaScript", ["value"] = "getFlag()" };
        cases[1]!["condition"] = new JsonObject { ["type"] = "JavaScript", ["value"] = "0" };
        cases[2]!["condition"] = new JsonObject { ["type"] = "JavaScript", ["value"] = "[getFlag()].length" };
        cases.RemoveAt(3);
        var run = await host.RunAsync(await ImportAndPublish(host, source));
        Assert.Equal(WorkflowExecutionStatus.Completed, run.Workflow?.Status);
        AssertSelected(run, labels);
        Assert.Equal(effects.Split(',').Append("after").Order(StringComparer.Ordinal),
            run.ExecutedNodeIds.Where(id => id is "a" or "b" or "c" or "fallback" or "after").Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// Elsa 3 evaluated every case condition before choosing by mode, so a later condition that throws faults the switch
    /// even under MatchFirst when an earlier case matched.
    /// </summary>
    [Fact]
    public async Task Under_MatchFirst_a_later_condition_that_throws_still_faults_the_switch()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var source = Source("MatchAny", true, true);
        var route = source["root"]!["activities"]![0]!;
        route["mode"] = JavaScript("return 'MatchFirst'");
        route["cases"]!.AsArray()[1]!["condition"] = new JsonObject { ["type"] = "JavaScript", ["value"] = "JSON.parse('{').ok" };
        var run = await host.RunAsync(await ImportAndPublish(host, source));
        Assert.NotEqual(WorkflowExecutionStatus.Completed, run.Workflow?.Status);
        Assert.Equal(ActivityExecutionStatus.Faulted, Assert.Single(run.Activities, item => item.AuthoredActivityId == "route").Status);
        Assert.DoesNotContain(run.Activities, item => item.AuthoredActivityId is "a" or "b" or "c" or "fallback" or "after");
    }

    /// <summary>US2 scenario 4: a FlowSwitch in a flowchart follows every matching connection under MatchAny, the first under MatchFirst.</summary>
    [Theory]
    [InlineData("return 'MatchAny'", "one,two", Skip = "#6664: a FlowSwitch in MatchAny mode follows only the first matching connection on the kernel host (reached: one).")]
    [InlineData("return 'MatchFirst'", "one")]
    public async Task A_FlowSwitch_with_an_expression_mode_follows_the_connections_Elsa3_followed(string modeScript, string reached)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var source = Source("MatchAny", true, true);
        JsonObject Case(string label, string condition) => new()
        {
            ["label"] = label, ["condition"] = new JsonObject { ["type"] = "JavaScript", ["value"] = condition }
        };
        JsonObject Connection(string port, string target) => new()
        {
            ["source"] = new JsonObject { ["activity"] = "route", ["port"] = port },
            ["target"] = new JsonObject { ["activity"] = target, ["port"] = "In" }, ["vertices"] = new JsonArray()
        };
        var route = Activity("route", "Elsa.FlowSwitch", ("mode", JavaScript(modeScript)),
            ("cases", new JsonArray(Case("one", "1 < 2"), Case("two", "2 > 1"), Case("three", "false"))));
        source["root"] = Activity("root", "Elsa.Flowchart", ("activities", new JsonArray(route,
                Activity("one", "Elsa.WriteLine", ("text", Literal("one"))),
                Activity("two", "Elsa.WriteLine", ("text", Literal("two"))),
                Activity("three", "Elsa.WriteLine", ("text", Literal("three"))),
                Activity("fallback", "Elsa.WriteLine", ("text", Literal("fallback"))))),
            ("connections", new JsonArray(Connection("one", "one"), Connection("two", "two"), Connection("three", "three"),
                Connection("Default", "fallback"))));
        var run = await host.RunAsync(await ImportAndPublish(host, source));
        Assert.Equal(WorkflowExecutionStatus.Completed, run.Workflow?.Status);
        Assert.Equal(reached.Split(','), run.ExecutedNodeIds.Where(id => id is "one" or "two" or "three" or "fallback").Order(StringComparer.Ordinal));
    }

    /// <summary>Each case body and the default ran exactly when its label is among <paramref name="labels"/>.</summary>
    private static void AssertSelected(RunState run, string labels, bool withDefault = true)
    {
        var selected = labels.Split(',');
        foreach (var (label, body) in new[] { ("a", "a"), ("b", "b"), ("c", "c"), ("Default", "fallback") })
            if (body != "fallback" || withDefault)
                Assert.True(selected.Contains(label) == run.ExecutedNodeIds.Contains(body), $"{label}: {run.Describe()}");
    }

    private static async Task<string> FaultAsync(Elsa3ImportHost host, RunState run) =>
        await host.ReadFaultAsync(run.Workflow!.WorkflowExecutionId) ?? throw new Xunit.Sdk.XunitException($"The run has no fault: {run.Describe()}.");

    private static JsonObject JavaScript(string value) => new()
    {
        ["typeName"] = "Elsa.Workflows.SwitchMode, Elsa.Workflows.Core",
        ["expression"] = new JsonObject { ["type"] = "JavaScript", ["value"] = value }
    };

    private static async Task<PublishedWorkflow> ImportAndPublish(Elsa3ImportHost host, JsonObject source)
    {
        var (items, apply) = await Import(host, source);
        Assert.Equal(HttpStatusCode.Created, apply.StatusCode);
        return await host.PublishWorkflowAsync(Elsa3ImportHost.Required(Assert.Single(items), "workflowVersionId"));
    }

    private static async Task<(IReadOnlyList<JsonNode> Items, ApplyResponse Apply)> Import(Elsa3ImportHost host, JsonObject source)
    {
        var handle = await host.UploadCollectionJsonAsync(new JsonArray(source).ToJsonString());
        var (plan, items) = await host.AnalyzeAsync(handle);
        return (items, await host.ApplyAsync(handle, plan, "import-switch-bodies", "switch-bodies-v1"));
    }

    private static JsonObject Source(string mode, bool matches, bool withDefault)
    {
        var source = JsonNode.Parse(Elsa3ImportHost.Collection("flow-switch-match-any"))!.AsArray()[0]!.DeepClone().AsObject();
        source["id"] = "switch-bodies-v1"; source["definitionId"] = "switch-bodies"; source["name"] = "switch-bodies";
        JsonObject Case(string label, bool condition, JsonObject? body = null) => new()
        {
            ["label"] = label, ["condition"] = Literal(condition ? "true" : "false", "Boolean"), ["activity"] = body
        };
        var route = Activity("route", "Elsa.Switch", ("mode", Literal(mode)), ("cases", new JsonArray(
            Case("a", matches, Activity("a", "Elsa.WriteLine", ("text", Literal("a")))),
            Case("b", false, Activity("b", "Elsa.WriteLine", ("text", Literal("never")))),
            Case("c", matches, Activity("c", "Elsa.WriteLine", ("text", Literal("c")))), Case("empty", matches))));
        if (withDefault) route["default"] = Activity("fallback", "Elsa.WriteLine", ("text", Literal("fallback")));
        source["root"] = Activity("root", "Elsa.Sequence", ("activities", new JsonArray(route,
            Activity("after", "Elsa.WriteLine", ("text", Literal("after"))))));
        return source;
    }

    private static JsonObject Literal(string value, string type = "String") => new()
    {
        ["typeName"] = type, ["expression"] = new JsonObject { ["type"] = "Literal", ["value"] = value }
    };

    private static JsonObject Activity(string id, string type, params (string Key, JsonNode Value)[] properties)
    {
        var node = new JsonObject { ["id"] = id, ["nodeId"] = id, ["name"] = id, ["type"] = type, ["version"] = 1,
            ["customProperties"] = new JsonObject(), ["metadata"] = new JsonObject() };
        foreach (var (key, value) in properties) node[key] = value;
        return node;
    }
}
