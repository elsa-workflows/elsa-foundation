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
        check(NativeActivityCatalog.Resolve("Elsa.Timer", "timer") == typeof(Timer),
            "declared keys resolve to their native implementations");
        check(PrototypeCompositeCatalog.Supported.Keys.Order(StringComparer.Ordinal).SequenceEqual(CompositeKeys.Order(StringComparer.Ordinal)) &&
              PrototypeCompositeCatalog.Supported.Keys.All(key => Refusal(key, "composite") is { Node: "composite" }),
            $"the shipped bridge refuses all {CompositeKeys.Length} activities in the simulator's composite catalog ({Keys(PrototypeCompositeCatalog.Supported)})");
        check(Refusal("Elsa.Flowchart", "flow") is { Node: "flow" } && Refusal("Elsa.Complete", "complete") is { Node: "complete" },
            "the shipped bridge refuses Flowchart and Complete");
        check(new[] { "Event", "PublishEvent", "Delay", "DispatchWorkflow", "CreateUserTask", "HttpEndpoint", "WriteHttpResponse" }
                .All(name => Refusal($"Elsa.{name}", "waiting-activity") is { Node: "waiting-activity" }),
            "the ported activity keys require their installed module registrations");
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
        "Elsa.Timer", "Elsa.Cron",
    ];

    // The simulator composite catalog contains the ported structural activities.
    private static readonly string[] CompositeKeys =
    [
        "Elsa.Sequence", "Elsa.If", "Elsa.Switch", "Elsa.For", "Elsa.ForEach", "Elsa.While", "Elsa.Do", "Elsa.Parallel",
        "Elsa.Flowchart", "Elsa.Complete",
    ];

    private static string Keys(IReadOnlyDictionary<string, Type> catalog) => string.Join(", ", catalog.Keys.Order(StringComparer.Ordinal));

    private static NativeActivityUnsupportedException? Refusal(string type, string node)
    {
        try { NativeActivityCatalog.Resolve(type, node); return null; }
        catch (NativeActivityUnsupportedException refused) { return refused; }
    }
}
