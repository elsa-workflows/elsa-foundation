using Elsa.Workflows.Runtime.KernelHost;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;

namespace Kernel.Native.Run;

/// <summary>Installed mapping does not resolve test activities or bare designer keys.</summary>
internal static class CatalogChecks
{
    internal static void Run(Action<bool, string> check)
    {
        Console.WriteLine("activity catalog");
        check(PrototypeCompositeCatalog.Supported.Keys.Order(StringComparer.Ordinal).SequenceEqual(CompositeKeys.Order(StringComparer.Ordinal)) &&
              PrototypeCompositeCatalog.Supported.Keys.All(key => Refusal(key, "composite") is { Node: "composite" }),
            $"installed mapping refuses all {CompositeKeys.Length} activities in the simulator's composite catalog ({Keys(PrototypeCompositeCatalog.Supported)})");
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

    // The simulator composite catalog contains the ported structural activities.
    private static readonly string[] CompositeKeys =
    [
        "Elsa.Sequence", "Elsa.If", "Elsa.Switch", "Elsa.For", "Elsa.ForEach", "Elsa.While", "Elsa.Do", "Elsa.Parallel",
        "Elsa.Flowchart", "Elsa.Complete",
    ];

    private static string Keys(IReadOnlyDictionary<string, Type> catalog) => string.Join(", ", catalog.Keys.Order(StringComparer.Ordinal));

    private static NativeMappingRefusedException? Refusal(string type, string node)
    {
        try { NativeExecutableMapper.Map(Executable(Node(node, type, descriptor: new { }))); return null; }
        catch (NativeMappingRefusedException refused) { return refused; }
    }
}
