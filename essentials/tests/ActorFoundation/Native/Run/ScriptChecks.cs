using System.Text.Json.Nodes;
using static Kernel.Native.Binding;
using static Kernel.Native.Wf;
using static Kernel.Native.TestWf;

namespace Kernel.Native.Run;

/// <summary>
/// The release 1 ports of the old core's Inline and RunJavaScript (K6; GA test drive card 3). RunJavaScript runs on the
/// host's engine; here a stand-in engine runs named programs, since what is checked is the activity, not JavaScript.
/// </summary>
internal static class ScriptChecks
{
    private static Node Script(string id, Binding script, Binding? arguments = null, Binding? possibleOutcomes = null)
    {
        var node = Wf.Node<PrototypeRunJavaScript>(id, ("Script", script));
        if (arguments is not null) node.Inputs["Arguments"] = arguments;
        if (possibleOutcomes is not null) node.Inputs["PossibleOutcomes"] = possibleOutcomes;
        return node;
    }

    /// <summary>Programs by their text: each sees only its arguments, as the old core's sandbox does.</summary>
    private sealed class Engine : INativeScripts
    {
        public int Calls;

        public ValueTask<NativeScriptResult> EvaluateAsync(string script, JsonObject arguments, bool undefinedAsNull, CancellationToken cancellationToken)
        {
            Calls++;
            return script switch
            {
                "policy" => Value(JsonValue.Create(undefinedAsNull ? "null" : "dropped")),
                "sum" => Value(JsonValue.Create(arguments["a"]!.GetValue<int>() + arguments["b"]!.GetValue<int>())),
                // `return args.choice`: ordinary data, which never selects (spec 1208 FR-008).
                "pick" => Value(arguments["choice"]?.DeepClone()),
                // `return complete(args.choice, args.choice)`: selects the one name.
                "choose" => new(new NativeScriptResult(arguments["choice"]?.DeepClone(), NativeScriptSelection.Named, [arguments["choice"]!.GetValue<string>()])),
                // `return complete(1, ['approve', 'reject'])` and `return complete(1, [])`.
                "several" => new(new NativeScriptResult(JsonValue.Create(1), NativeScriptSelection.Named, ["approve", "reject"])),
                "empty" => new(new NativeScriptResult(JsonValue.Create(1), NativeScriptSelection.Empty)),
                "doneplus" => new(new NativeScriptResult(JsonValue.Create(1), NativeScriptSelection.Named, ["Done", "approve"])),
                // `return complete(1, null)`: the engine refuses the completion value (FR-007b).
                "invalid" => throw new NativeScriptCompletionException("VF-ACT-006", "complete() outcomes must be a string or a list of strings."),
                "touch" => Touch(arguments),
                "throw" => throw new InvalidOperationException("the script threw"),
                "timeout" => throw new OperationCanceledException("engine timeout"),
                _ => throw new ArgumentException($"no program '{script}'"),
            };
        }

        private static ValueTask<NativeScriptResult> Value(JsonNode? value) => new(new NativeScriptResult(value));

        // A program that changes its args changes nothing of the workflow's: args is the program's own copy (spec 1228).
        private static ValueTask<NativeScriptResult> Touch(JsonObject arguments)
        {
            arguments["a"] = 99;
            return Value(JsonValue.Create("touched"));
        }
    }

    private static IEnumerable<Workflow> Workflows()
    {
        yield return Workflow("script-values", Sequence("root",
                Inline("inline", Expr("x * 2")).Capture("doubled"),
                Script("sum", "sum", Literal(new JsonObject { ["a"] = 3, ["b"] = 4 })).Capture("sum", "Value"),
                Script("blank", " ").Capture("blank", "Value"),
                Set("out", "output", Expr("doubled + ' ' + sum + ' ' + blank")), Hold()),
            ("x", 3), ("doubled", null), ("sum", null), ("blank", "unset"), ("output", null));

        // Spec 1208: a returned value never selects, even one that names a possible outcome, so the step completes Done
        // (FR-008, FR-002); only a returned complete(result, outcomes) selects (FR-007): a declared name, a number's text
        // naming a numeric possible outcome, or Done itself.
        yield return Workflow("script-routes", Sequence("root",
                Flowchart("flow",
                    [
                        Script("plain", "pick", Literal(new JsonObject { ["choice"] = "approve" }), Literal(new JsonArray("approve", "reject"))),
                        Set("p", "first", "done"),
                        Set("wrong", "first", "approve"),
                        Script("choose", "choose", Literal(new JsonObject { ["choice"] = "approve" }), Literal(new JsonArray("approve", "reject"))),
                        Set("c", "second", "approve"),
                        Script("number", "choose", Literal(new JsonObject { ["choice"] = "7" }), Literal(new JsonArray(7, "eight"))),
                        Set("n", "third", "7"),
                        Script("done", "choose", Literal(new JsonObject { ["choice"] = "Done" }), Literal(new JsonArray("approve"))),
                        Set("d", "fourth", "done"),
                    ],
                    [
                        new("plain", "p"), new("plain", "wrong", "approve"), new("p", "choose"), new("choose", "c", "approve"),
                        new("c", "number"), new("number", "n", "7"), new("n", "done"), new("done", "d"),
                    ]),
                Set("out", "output", Expr("first + ' ' + second + ' ' + third + ' ' + fourth")), Hold()),
            ("first", null), ("second", null), ("third", null), ("fourth", null), ("output", null));

        // Every name a completion selects is followed, as Elsa 3's setOutcomes fired each (#6279), and an explicitly empty
        // selection follows none, not even Done.
        yield return Workflow("script-selects", Sequence("root",
                Flowchart("several",
                    [
                        Script("both", "several", null, Literal(new JsonArray("approve", "reject"))),
                        Set("a", "approved", "yes"),
                        Set("r", "rejected", "yes"),
                        Set("x", "done", "yes"),
                    ],
                    [new("both", "a", "approve"), new("both", "r", "reject"), new("both", "x")]),
                Flowchart("empty",
                    [
                        Script("none", "empty", null, Literal(new JsonArray("approve", "reject"))).Capture("noneRan", "Value"),
                        Set("nd", "noneDone", "yes"),
                        Set("na", "noneApproved", "yes"),
                    ],
                    [new("none", "nd"), new("none", "na", "approve")]),
                Set("out", "output", Expr("approved + ' ' + rejected + ' ' + done + ' ' + noneRan + ' ' + noneDone + ' ' + noneApproved")), Hold()),
            ("approved", "no"), ("rejected", "no"), ("done", "no"), ("noneRan", null), ("noneDone", "no"), ("noneApproved", "no"), ("output", null));

        // An empty selection on a gateway node routes its edges dead too, so a join behind it is released. 'other' runs
        // first and waits at the join, so only the dead edge from 'none' can release it.
        yield return Workflow("script-selects-join", Sequence("root",
                Flowchart("gated",
                    [
                        Set("split", "started", "yes"),
                        Script("none", "empty", null, Literal(new JsonArray("approve"))),
                        Set("other", "otherRan", "yes"),
                        Set("j", "joined", "yes"),
                    ],
                    [new("split", "other"), new("split", "none"), new("none", "j", "approve"), new("other", "j")],
                    ("split", Gateway.ParallelFork), ("none", Gateway.Decision), ("j", Gateway.InclusiveJoin)),
                Set("out", "output", Expr("started + ' ' + otherRan + ' ' + joined")), Hold()),
            ("started", "no"), ("otherRan", "no"), ("joined", "no"), ("output", null));

        // The program's copy of its arguments is its own.
        yield return Workflow("script-frozen", Sequence("root",
                Set("args", "args", Literal(new JsonObject { ["a"] = 1 })),
                Script("touch", "touch", Var("args")),
                Set("out", "output", Expr("'' + args.a")), Hold()),
            ("args", null), ("output", null));

        // The workflow's UndefinedAsNull policy (spec 1232) reaches the engine with each program.
        foreach (var policy in new[] { false, true })
        {
            var root = Sequence("root", Script("js", "policy").Capture("output", "Value"), Hold());
            yield return new Workflow($"script-policy-{policy}", root, new Dictionary<string, JsonNode?> { ["output"] = null }) { UndefinedAsNull = policy };
        }

        yield return Workflow("script-throws", Script("js", "throw"));
        // The engine's own timeout, with the turn's token not cancelled, faults the activity.
        yield return Workflow("script-timeout", Script("js", "timeout"));
        yield return Workflow("script-number", Script("js", Binding.Literal(5)));
        // A blank script reads no arguments, as the old core builds no request for one.
        yield return Workflow("script-blank-arguments", Sequence("root", Script("js", " ", Literal(new JsonArray(1))).Capture("v", "Value"), Set("o", "output", "ran"), Hold()), ("output", null));
        yield return Workflow("script-arguments", Script("js", "sum", Literal(new JsonArray(1, 2))));
        yield return Workflow("script-outcomes", Script("js", "sum", Literal(new JsonObject { ["a"] = 1, ["b"] = 2 }), Literal(new JsonArray(new JsonObject()))));
        Binding Possible() => Literal(new JsonArray("approve", "reject"));
        // A name outside Done and the possible outcomes, and an invalid completion value, fault as on the default runtime.
        yield return Workflow("script-undeclared", Script("js", "choose", Literal(new JsonObject { ["choice"] = "maybe" }), Possible()));
        yield return Workflow("script-invalid", Script("js", "invalid", null, Possible()));
        // Done stands alone in a selection, as on the default runtime.
        yield return Workflow("script-done-plus", Script("js", "doneplus", null, Possible()));
        foreach (var child in new[] { "script-throws", "script-timeout", "script-number", "script-arguments", "script-outcomes",
                     "script-undeclared", "script-invalid", "script-done-plus" })
            yield return Workflow("script-parent-" + child, Sequence("root", Dispatch("child", child, wait: true).Capture("result"), Hold()), ("result", null));
    }

    // A wait that never ends keeps an Ephemeral instance, and its state, in memory to be read.
    private static Node Hold() => Event("hold", "never");

    internal static async Task RunAsync(Action<bool, string> check)
    {
        Console.WriteLine("activity ports: Inline and RunJavaScript");
        var registry = new WorkflowRegistry();
        foreach (var workflow in Workflows()) registry.Add(workflow);

        foreach (var mode in new[] { Modes.Ephemeral, Modes.Balanced, Modes.Durable })
        {
            var engine = new Engine();
            var store = new InMemoryStore(1, () => Environment.TickCount64);
            var owner = new Owner("scripts", 0, store, registry, new Network(), native: new NativeOptions { Scripts = engine });
            var bare = new Owner("bare", 0, new InMemoryStore(1, () => Environment.TickCount64), registry, new Network());
            await owner.StartAsync();
            await bare.StartAsync();

            async Task<NativeState?> Run(Owner on, string workflow)
            {
                var id = $"{workflow}-{mode}";
                on.Worker.Post(new Message($"{id}#start", InstanceRef.In(0, id), Kinds.Start, Start: NativeModel.Spec(workflow, mode)), fresh: true);
                await on.PumpAsync();
                return on.State($"0/{id}");
            }
            string? Output(NativeState? state) => state?.Variables.GetValueOrDefault("output")?.GetValue<string>();

            var values = await Run(owner, "script-values");
            check(Output(values) == "6 7 " && values!.Variables["blank"] is null && engine.Calls == 1,
                $"{mode}: Inline's result is its expression; RunJavaScript's Value is the program's; a blank script returns null and runs nothing ('{Output(values)}', {engine.Calls} call)");
            var routes = Output(await Run(owner, "script-routes"));
            check(routes == "done approve 7 done",
                $"{mode}: a returned value never selects (Done), and a returned completion selects its outcome, a number's text, or Done ('{routes}')");
            var policies = (Output(await Run(owner, "script-policy-False")), Output(await Run(owner, "script-policy-True")));
            check(policies == ("dropped", "null"), $"{mode}: RunJavaScript passes the workflow's UndefinedAsNull policy to the engine ({policies})");
            var frozen = Output(await Run(owner, "script-frozen"));
            check(frozen == "1", $"{mode}: a program that changes its arguments changes nothing of the workflow's ('{frozen}')");

            async Task<string?> Code(Owner on, string workflow) =>
                Values.To<ActivityFault>(Values.To<DispatchResult>((await Run(on, "script-parent-" + workflow))?.Variables.GetValueOrDefault("result"))?.Fault)?.Code;
            var unavailable = await Code(bare, "script-throws");
            check(unavailable == "javascript.unavailable", $"{mode}: a script on a host without an engine faults ({unavailable})");
            var thrown = await Code(owner, "script-throws");
            check(thrown == "javascript.failed", $"{mode}: a program that throws faults the activity ({thrown})");
            var timeout = await Code(owner, "script-timeout");
            var number = await Code(owner, "script-number");
            var blankArguments = Output(await Run(owner, "script-blank-arguments"));
            check(timeout == "javascript.failed" && number == "javascript.script.invalid" && blankArguments == "ran",
                $"{mode}: the engine's own timeout faults, a script that is no string faults, and a blank script reads no arguments ({timeout}, {number}, {blankArguments})");
            var arguments = await Code(owner, "script-arguments");
            var outcomes = await Code(owner, "script-outcomes");
            check(arguments == "javascript.arguments.invalid" && outcomes == "javascript.outcomes.invalid",
                $"{mode}: arguments that are no object, and possible outcomes that are no strings or numbers, fault ({arguments}, {outcomes})");
            var undeclared = await Code(owner, "script-undeclared");
            var invalid = await Code(owner, "script-invalid");
            check(undeclared == PrototypeRunJavaScript.InvalidSelectionCode && invalid == PrototypeRunJavaScript.InvalidSelectionCode,
                $"{mode}: a selected name that is not Done or a possible outcome, and an invalid completion value, fault with VF-ACT-006 ({undeclared}, {invalid})");
            var selects = Output(await Run(owner, "script-selects"));
            var donePlus = await Code(owner, "script-done-plus");
            var gated = Output(await Run(owner, "script-selects-join"));
            check(gated == "yes yes yes", $"{mode}: an empty selection on a gateway node routes its edges dead, and the join behind it is released ('{gated}')");
            check(selects == "yes yes no 1 no no" && donePlus == PrototypeRunJavaScript.InvalidSelectionCode,
                $"{mode}: every selected outcome is followed, an empty selection follows none, and Done beside another name faults ('{selects}', {donePlus})");
        }
    }
}
