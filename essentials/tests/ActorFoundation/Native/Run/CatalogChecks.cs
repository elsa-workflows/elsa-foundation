namespace Kernel.Native.Run;

/// <summary>The transitional native bridge resolves only declared activity keys.</summary>
internal static class CatalogChecks
{
    internal static void Run(Action<bool, string> check)
    {
        Console.WriteLine("activity catalog");
        var supported = NativeActivityCatalog.Supported;
        check(supported.Count == 11 && supported.Values.Distinct().Count() == supported.Count,
            $"11 declared activities map to their native implementations ({supported.Count})");
        check(supported.All(entry => entry.Key == $"Elsa.{entry.Value.Name}" && typeof(ActivityBase).IsAssignableFrom(entry.Value)),
            "each native bridge uses the activity's declared key");
        check(NativeActivityCatalog.Resolve("Elsa.HttpEndpoint", "in") == typeof(HttpEndpoint) &&
              NativeActivityCatalog.Resolve(CreateUserTask.ActivityType, "task") == typeof(CreateUserTask),
            "declared keys resolve to their native implementations");
        check(PrototypeCompositeCatalog.Supported.Count == 8 &&
              PrototypeCompositeCatalog.Supported.Keys.All(key => Refusal(key, "composite") is { Node: "composite" }),
            "all eight ported composites require their module in the shipped bridge");
        check(Refusal("Elsa.Activities.Switch.Activities.Switch", "legacy") is { Node: "legacy" } &&
              Refusal("Elsa.CompensationScope", "scope") is { Node: "scope" } &&
              Refusal("Elsa.EvaluateDecision", "decision") is { Node: "decision" } &&
              Refusal("Elsa.SendHttpRequest", "send") is { Node: "send" } &&
              Refusal("Elsa.RunJavaScript", "script") is { Node: "script" } &&
              new[] { "WriteLine", "WriteLines", "Fault", "Inline", "Break" }.All(name => Refusal($"Elsa.{name}", "primitive") is { Node: "primitive" }),
            "CLR names and activities without a native implementation do not resolve through the bridge");
    }

    private static NativeActivityUnsupportedException? Refusal(string type, string node)
    {
        try { NativeActivityCatalog.Resolve(type, node); return null; }
        catch (NativeActivityUnsupportedException refused) { return refused; }
    }
}
