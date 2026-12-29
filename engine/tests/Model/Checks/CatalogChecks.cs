using Elsa.Workflows.Engine.Serving;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>Installed mapping does not resolve test activities or bare designer keys.</summary>
internal static class CatalogChecks
{
    internal static void Run(Action<bool, string> check)
    {
        Console.WriteLine("activity catalog");
        check(CompositeKeys.All(key => Refusal(key, "composite") is { Node: "composite" }),
            $"installed mapping refuses all {CompositeKeys.Length} structural activities without a registration");
        check(Refusal("Elsa.Flowchart", "flow") is { Node: "flow" } && Refusal("Elsa.Complete", "complete") is { Node: "complete" },
            "installed mapping refuses Flowchart and Complete");
        check(new[] { "Event", "PublishEvent", "Delay", "DispatchWorkflow", "CreateUserTask", "HttpEndpoint", "WriteHttpResponse", "Timer", "Cron" }
                .All(name => Refusal($"Elsa.{name}", "waiting-activity") is { Node: "waiting-activity" }),
            "the ported activity keys require their installed module registrations");
        check(Refusal("Elsa.Activities.Switch.Activities.Switch", "legacy") is { Node: "legacy" } &&
              Refusal("Elsa.CompensationScope", "scope") is { Node: "scope" } &&
              Refusal("Elsa.EvaluateDecision", "decision") is { Node: "decision" } &&
              Refusal("Elsa.SendHttpRequest", "send") is { Node: "send" } &&
              Refusal("Elsa.RunJavaScript", "script") is { Node: "script" } &&
              new[] { "WriteLine", "WriteLines", "Fault", "Inline", "Break" }.All(name => Refusal($"Elsa.{name}", "primitive") is { Node: "primitive" }),
            "CLR names and activities without a native implementation require an installed registration");
    }

    private static readonly string[] CompositeKeys =
    [
        "Elsa.Sequence", "Elsa.If", "Elsa.Switch", "Elsa.For", "Elsa.ForEach", "Elsa.While", "Elsa.Do", "Elsa.Parallel",
        "Elsa.Flowchart", "Elsa.Complete",
    ];

    private static NativeMappingRefusedException? Refusal(string type, string node)
    {
        try { NativeExecutableMapper.Map(Executable(Node(node, type, descriptor: new { })), EngineHostCapabilities.All, null); return null; }
        catch (NativeMappingRefusedException refused) { return refused; }
    }
}
