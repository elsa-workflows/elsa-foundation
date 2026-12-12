namespace Kernel.Native;

/// <summary>A declared activity without a native implementation during the transition.</summary>
public sealed class NativeActivityUnsupportedException(string node, string activityType)
    : InvalidOperationException($"Node '{node}' is a {activityType}, which the kernel does not know.")
{
    public string Node { get; } = node;
    public string ActivityType { get; } = activityType;
}

/// <summary>Maps declared activity keys to the native implementations that still run those activities.</summary>
public static class NativeActivityCatalog
{
    private static readonly Dictionary<string, Type> Runs = new(StringComparer.Ordinal)
    {
        ["Elsa.Sequence"] = typeof(Sequence),
        ["Elsa.If"] = typeof(If),
        ["Elsa.Switch"] = typeof(Switch),
        ["Elsa.For"] = typeof(For),
        ["Elsa.ForEach"] = typeof(ForEach),
        ["Elsa.While"] = typeof(While),
        ["Elsa.Do"] = typeof(Do),
        ["Elsa.Parallel"] = typeof(Parallel),
        ["Elsa.Break"] = typeof(Break),
        ["Elsa.Flowchart"] = typeof(Flowchart),
        ["Elsa.Complete"] = typeof(Complete),
        ["Elsa.WriteLine"] = typeof(WriteLine),
        ["Elsa.WriteLines"] = typeof(WriteLines),
        ["Elsa.Fault"] = typeof(Fault),
        ["Elsa.Inline"] = typeof(Inline),
        ["Elsa.RunJavaScript"] = typeof(RunJavaScript),
        ["Elsa.EvaluateDecision"] = typeof(EvaluateDecision),
        ["Elsa.CreateUserTask"] = typeof(CreateUserTask),
        ["Elsa.Event"] = typeof(Event),
        ["Elsa.PublishEvent"] = typeof(PublishEvent),
        ["Elsa.Delay"] = typeof(Delay),
        ["Elsa.DispatchWorkflow"] = typeof(DispatchWorkflow),
        ["Elsa.HttpEndpoint"] = typeof(HttpEndpoint),
        ["Elsa.WriteHttpResponse"] = typeof(WriteHttpResponse),
        ["Elsa.SendHttpRequest"] = typeof(SendHttpRequest),
        ["Elsa.Timer"] = typeof(Timer),
        ["Elsa.Cron"] = typeof(Cron),
    };

    private static readonly Dictionary<string, Type> IntrinsicTypes = new(StringComparer.Ordinal)
    {
        ["Elsa.SetVariable"] = typeof(SetVariable),
        ["Elsa.SetOutput"] = typeof(SetOutput),
        ["Elsa.SetCorrelationId"] = typeof(SetCorrelationId),
        ["Elsa.SetInstanceName"] = typeof(SetInstanceName),
        ["Elsa.Finish"] = typeof(Finish),
    };

    public static IReadOnlyDictionary<string, Type> Supported => Runs;
    public static IReadOnlyDictionary<string, Type> Intrinsics => IntrinsicTypes;

    internal static bool IsBuiltIn(string key) => Runs.ContainsKey(key) || IntrinsicTypes.ContainsKey(key);

    public static Type Resolve(string key, string node) =>
        Runs.TryGetValue(key, out var type) || IntrinsicTypes.TryGetValue(key, out type)
            ? type
            : throw new NativeActivityUnsupportedException(node, key);
}
