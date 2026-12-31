using System.Text.Json.Nodes;
using static Elsa.Workflows.Engine.Model.Binding;
using static Elsa.Workflows.Engine.Model.Wf;
using static Elsa.Workflows.Engine.Model.TestWf;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>How a flowchart follows an activity that selects its own outcomes: several, or none at all (spec 1208, #6279).</summary>
internal static class OutcomeSelectionChecks
{
    /// <summary>Completes with <see cref="Names"/> as its selection.</summary>
    private sealed class SelectOutcomes : Activity<JsonNode?>
    {
        [Input] public JsonArray Names { get; set; } = [];

        protected override ValueTask<Transition> ExecuteAsync(TestContext context) =>
            new(Transition.Selecting(JsonValue.Create(1), [.. Names.Select(name => name!.GetValue<string>())]));
    }

    private static Node Select(string id, params string[] names) =>
        TestWf.Node<SelectOutcomes>(id, ("Names", Literal(new JsonArray([.. names.Select(name => (JsonNode)name)]))));

    private static IEnumerable<Workflow> Workflows()
    {
        yield return Workflow("select-several-or-none", Sequence("root",
                Flowchart("several",
                    [
                        Select("both", "approve", "reject"),
                        Set("a", "approved", "yes"),
                        Set("r", "rejected", "yes"),
                        Set("x", "done", "yes"),
                    ],
                    [new("both", "a", "approve"), new("both", "r", "reject"), new("both", "x")]),
                Flowchart("empty",
                    [
                        Select("none").Capture("noneRan"),
                        Set("nd", "noneDone", "yes"),
                        Set("na", "noneApproved", "yes"),
                    ],
                    [new("none", "nd"), new("none", "na", "approve")]),
                Set("out", "output", Expr("approved + ' ' + rejected + ' ' + done + ' ' + noneRan + ' ' + noneDone + ' ' + noneApproved")), Hold()),
            ("approved", "no"), ("rejected", "no"), ("done", "no"), ("noneRan", null), ("noneDone", "no"), ("noneApproved", "no"), ("output", null));

        // 'other' runs first and waits at the join, so only the dead edge from 'none' can release it.
        yield return Workflow("select-none-before-join", Sequence("root",
                Flowchart("gated",
                    [
                        Set("split", "started", "yes"),
                        Select("none"),
                        Set("other", "otherRan", "yes"),
                        Set("j", "joined", "yes"),
                    ],
                    [new("split", "other"), new("split", "none"), new("none", "j", "approve"), new("other", "j")],
                    ("split", Gateway.ParallelFork), ("none", Gateway.Decision), ("j", Gateway.InclusiveJoin)),
                Set("out", "output", Expr("started + ' ' + otherRan + ' ' + joined")), Hold()),
            ("started", "no"), ("otherRan", "no"), ("joined", "no"), ("output", null));
    }

    // A wait that never ends keeps an Ephemeral instance, and its state, in memory to be read.
    private static Node Hold() => Event("hold", "never");

    internal static async Task RunAsync(Action<bool, string> check)
    {
        Console.WriteLine("outcome selection");
        var registry = new WorkflowRegistry();
        foreach (var workflow in Workflows()) registry.Add(workflow);

        foreach (var mode in new[] { Modes.Ephemeral, Modes.Balanced, Modes.Durable })
        {
            var owner = new Owner("outcomes", 0, new InMemoryFixture(1, () => Environment.TickCount64).Store, registry, new Network());
            await owner.StartAsync();

            async Task<string?> Output(string workflow)
            {
                var id = $"{workflow}-{mode}";
                owner.Worker.Post(new Message($"{id}#start", InstanceRef.In(0, id), Kinds.Start, Start: NativeModel.Spec(workflow, mode)), fresh: true);
                await owner.PumpAsync();
                return owner.State($"0/{id}")?.Variables.GetValueOrDefault("output")?.GetValue<string>();
            }

            var selects = await Output("select-several-or-none");
            check(selects == "yes yes no 1 no no", $"{mode}: every selected outcome is followed, and an empty selection follows none ('{selects}')");
            var gated = await Output("select-none-before-join");
            check(gated == "yes yes yes", $"{mode}: an empty selection on a gateway node routes its edges dead, and the join behind it is released ('{gated}')");
        }
    }
}
