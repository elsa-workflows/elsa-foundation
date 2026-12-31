using System.Text.Json.Nodes;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Elsa.Workflows.Engine.Persistence.InMemory.Testing;

namespace Elsa.Workflows.Engine.Simulation;

internal static class NativeScenarios
{
    internal static Task Cascade(Action<bool, string> check) => CascadePageChecks.Run(check, Tree);
    internal static Task Publication(Action<bool, string> check) => EventIdentityChecks.Run(check, Publisher);

    private static ScenarioActor Tree(int count)
    {
        var workflows = new WorkflowRegistry()
            .Add(Wf.Workflow("leaf", TestWf.Delay("waiting", 100_000)))
            .Add(Wf.Workflow("tree", TestWf.Parallel("branches", null,
                Enumerable.Range(0, count).Select(index => TestWf.Dispatch($"dispatch-{index}", "leaf", wait: true)).ToArray())));
        return Create(workflows, balanced: true);
    }

    private static ScenarioActor Publisher(string escaped)
    {
        var exact = JsonValue.Create(escaped);
        var registry = new WorkflowRegistry()
            .Add(Wf.Workflow("exact", TestWf.Publish("publish", "Order-7", Binding.Literal(exact))))
            .Add(Wf.Workflow("excess", TestWf.Publish("publish", "Order-7", Binding.Literal(JsonValue.Create(escaped + "x")))))
            .Add(Wf.Workflow("absent", TestWf.Publish("publish", "Order-7")))
            .Add(Wf.Workflow("empty", TestWf.Publish("publish", "Order-7", "")));
        return Create(registry, balanced: false);
    }

    internal static RecoveryChecks Recovery => new(RecoveryActor, CompletedAsExpected,
        NativeKinds.Timer, NativeKinds.Resume, NativeKinds.Cancel);

    private static ScenarioActor RecoveryActor(string definition)
    {
        Node Branch(string name) => TestWf.Sequence("sequence-" + name, TestWf.Delay("delay-" + name, 100), Wf.Set("set-" + name, name, true));
        var root = definition switch
        {
            "timers" => TestWf.Parallel("pair", null, Branch("one"), Branch("two")),
            "timer" => TestWf.Sequence("sequence", TestWf.Delay("delay", 100), Wf.Set("finished-delay", "result", "continued")),
            "waiting" => TestWf.Sequence("sequence", TestWf.Event("wait", "approval"), Wf.Set("continue", "outcome", "matched")),
            _ => throw new ArgumentOutOfRangeException(nameof(definition))
        };
        return Create(new WorkflowRegistry().Add(Wf.Workflow(definition, root)), balanced: true, requestId: "start");
    }

    private static bool CompletedAsExpected(string definition, string payload)
    {
        var state = Json.Read<NativeState>(payload);
        return definition switch
        {
            "timers" => state.Waits.Count == 0 && state.Variables.GetValueOrDefault("one")?.GetValue<bool>() == true &&
                state.Variables.GetValueOrDefault("two")?.GetValue<bool>() == true,
            "timer" => state.Waits.Count == 0 && state.Variables.GetValueOrDefault("result")?.GetValue<string>() == "continued",
            "waiting" => state.Variables.GetValueOrDefault("outcome")?.GetValue<string>() == "matched" &&
                state.Results.GetValueOrDefault("wait")?["Payload"]?.GetValue<string>() == "after",
            _ => throw new ArgumentOutOfRangeException(nameof(definition))
        };
    }

    private static ScenarioActor Create(WorkflowRegistry registry, bool balanced, string? requestId = null) =>
        new(new WorkflowActor([new NativeExecutionModel(registry, new NativeOptions())]),
            WorkflowContributions.Supported.ToArray(), InMemoryWorkflowContributions.Supported.ToArray(),
            (ingress, reads, scope) =>
            {
                var runtime = new WorkflowRuntime(ingress, reads);
                return async definition =>
                {
                    var start = balanced ? NativeExecutionModel.Start(definition, Modes.Balanced) : NativeExecutionModel.Start(definition);
                    var opened = await runtime.StartAsync(scope, requestId ?? definition, start);
                    return opened.Actor!.Value;
                };
            });
}
