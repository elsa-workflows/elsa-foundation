namespace Kernel.Native.Run;

/// <summary>The transitional native bridge resolves only declared activity keys.</summary>
internal static class CatalogChecks
{
    internal static void Run(Action<bool, string> check)
    {
        Console.WriteLine("activity catalog");
        var supported = NativeActivityCatalog.Supported;
        check(supported.Keys.Order(StringComparer.Ordinal).SequenceEqual(BridgedKeys.Order(StringComparer.Ordinal)) &&
              supported.Values.Distinct().Count() == supported.Count,
            $"the {BridgedKeys.Length} bridged activities map to their native implementations ({Keys(supported)})");
        check(supported.All(entry => entry.Key == $"Elsa.{entry.Value.Name}" && typeof(ActivityBase).IsAssignableFrom(entry.Value)),
            "each native bridge uses the activity's declared key");
        check(Refusal("Elsa.HttpEndpoint", "in") is { Node: "in" } &&
              Refusal("Elsa.WriteHttpResponse", "out") is { Node: "out" } &&
              NativeActivityCatalog.Resolve(CreateUserTask.ActivityType, "task") == typeof(CreateUserTask),
            "HTTP keys require their module while the user-task bridge retains its declared key");
        check(PrototypeCompositeCatalog.Supported.Keys.Order(StringComparer.Ordinal).SequenceEqual(ModuleKeys.Order(StringComparer.Ordinal)) &&
              PrototypeCompositeCatalog.Supported.Keys.All(key => Refusal(key, "composite") is { Node: "composite" }),
            $"the shipped bridge refuses all {ModuleKeys.Length} activities in the simulator's composite catalog ({Keys(PrototypeCompositeCatalog.Supported)})");
        check(Refusal("Elsa.Flowchart", "flow") is { Node: "flow" } && Refusal("Elsa.Complete", "complete") is { Node: "complete" },
            "the shipped bridge refuses Flowchart and Complete");
        check(new[] { "Event", "PublishEvent", "Delay", "DispatchWorkflow" }
                .All(name => Refusal($"Elsa.{name}", "waiting-activity") is { Node: "waiting-activity" }),
            "the four waiting activity keys require their installed module registrations");
        check(Refusal("Elsa.Activities.Switch.Activities.Switch", "legacy") is { Node: "legacy" } &&
              Refusal("Elsa.CompensationScope", "scope") is { Node: "scope" } &&
              Refusal("Elsa.EvaluateDecision", "decision") is { Node: "decision" } &&
              Refusal("Elsa.SendHttpRequest", "send") is { Node: "send" } &&
              Refusal("Elsa.RunJavaScript", "script") is { Node: "script" } &&
              new[] { "WriteLine", "WriteLines", "Fault", "Inline", "Break" }.All(name => Refusal($"Elsa.{name}", "primitive") is { Node: "primitive" }),
            "CLR names and activities without a native implementation do not resolve through the bridge");
    }

    // The bridge still runs these through native implementations; each port to a registered module moves its key below.
    private static readonly string[] BridgedKeys =
    [
        "Elsa.CreateUserTask", "Elsa.Timer", "Elsa.Cron",
    ];

    // Ported to registered activity modules: the shipped bridge refuses them, and the simulator runs their legacy twins.
    private static readonly string[] ModuleKeys =
    [
        "Elsa.Sequence", "Elsa.If", "Elsa.Switch", "Elsa.For", "Elsa.ForEach", "Elsa.While", "Elsa.Do", "Elsa.Parallel",
        "Elsa.Flowchart", "Elsa.Complete", "Elsa.Event", "Elsa.PublishEvent", "Elsa.Delay", "Elsa.DispatchWorkflow",
        "Elsa.HttpEndpoint", "Elsa.WriteHttpResponse",
    ];

    private static string Keys(IReadOnlyDictionary<string, Type> catalog) => string.Join(", ", catalog.Keys.Order(StringComparer.Ordinal));

    private static NativeActivityUnsupportedException? Refusal(string type, string node)
    {
        try { NativeActivityCatalog.Resolve(type, node); return null; }
        catch (NativeActivityUnsupportedException refused) { return refused; }
    }
}
