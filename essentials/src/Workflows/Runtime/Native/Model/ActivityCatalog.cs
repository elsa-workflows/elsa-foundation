namespace Kernel.Native;

/// <summary>A designer activity the kernel does not run, met where a definition is mapped onto the kernel.</summary>
public sealed class NativeActivityUnsupportedException(string node, string activityType, bool hidden)
    : InvalidOperationException(hidden
        ? $"Node '{node}' is a {activityType}, which the kernel does not run in release 1; a kernel host hides it ({NativeActivityCatalog.KernelUnsupportedSet})."
        : $"Node '{node}' is a {activityType}, which the kernel does not know.")
{
    public string Node { get; } = node;
    public string ActivityType { get; } = activityType;
    /// <summary>True for one of the release 1 activities the kernel leaves out; false for a type it does not know at all.</summary>
    public bool Hidden { get; } = hidden;
}

/// <summary>
/// The release 1 activity list (owner decision of 24 November, card 3 B): each designer activity the kernel runs, by its
/// catalog type key (the old core's CLR type name), to the Native type that runs it, and the recognized classic-only types. A kernel
/// host hides those classic-only types in Studio's toolbox with an availability set (<see cref="KernelUnsupportedSet"/>), configured in
/// code from this list so that it is kept once:
/// <code>
/// services.Configure&lt;ActivityAvailabilityOptions&gt;(options =&gt;
/// {
///     options.Sets[NativeActivityCatalog.KernelUnsupportedSet] = [.. NativeActivityCatalog.Unsupported];
///     options.Exclude.Sets = [.. options.Exclude.Sets, NativeActivityCatalog.KernelUnsupportedSet];
/// });
/// </code>
/// and the mapping onto the kernel refuses a definition that holds one (<see cref="Resolve"/>), since availability decides
/// only what can be added (ADR 0026), and an imported or older definition can still hold a hidden activity. A published node
/// may carry an activity's declared type key (<c>Elsa.HttpEndpoint</c>) where the catalog has its CLR name; both resolve.
/// The engine intrinsics the palette always offers are placed as intrinsic nodes, not catalog activities; all five run
/// (owner decision of 25 November), mapped by their intrinsic keys (<see cref="Intrinsics"/>).
/// </summary>
public static class NativeActivityCatalog
{
    /// <summary>The name of the availability set that holds <see cref="Unsupported"/>.</summary>
    public const string KernelUnsupportedSet = "kernel-unsupported";

    private static readonly Dictionary<string, Type> Runs = new(StringComparer.Ordinal)
    {
        ["Elsa.Activities.Sequence.Activities.Sequence"] = typeof(Sequence),
        ["Elsa.Activities.If.Activities.If"] = typeof(If),
        ["Elsa.Activities.Switch.Activities.Switch"] = typeof(Switch),
        ["Elsa.Activities.For.Activities.For"] = typeof(For),
        ["Elsa.Activities.ForEach.Activities.ForEach"] = typeof(ForEach),
        ["Elsa.Activities.While.Activities.While"] = typeof(While),
        ["Elsa.Activities.Do.Activities.Do"] = typeof(Do),
        ["Elsa.Activities.Parallel.Activities.Parallel"] = typeof(Parallel),
        ["Elsa.Activities.Primitives.Activities.Break"] = typeof(Break),
        ["Elsa.Activities.Flowchart.Activities.Flowchart"] = typeof(Flowchart),
        ["Elsa.Activities.Graph.Runtime.Activities.GraphActivity"] = typeof(GraphActivity),
        ["Elsa.Activities.Graph.Runtime.Activities.Complete"] = typeof(Complete),
        ["Elsa.Activities.Primitives.Activities.WriteLine"] = typeof(WriteLine),
        ["Elsa.Activities.Primitives.Activities.WriteLines"] = typeof(WriteLines),
        ["Elsa.Activities.Primitives.Activities.Fault"] = typeof(Fault),
        ["Elsa.Activities.Primitives.Activities.Inline"] = typeof(Inline),
        ["Elsa.Activities.Scripting.Activities.RunJavaScript"] = typeof(RunJavaScript),
        [EvaluateDecision.ActivityType] = typeof(EvaluateDecision),
        ["Elsa.Activities.Primitives.Activities.CreateUserTask"] = typeof(CreateUserTask),
        ["Elsa.Activities.Primitives.Activities.Event"] = typeof(Event),
        ["Elsa.Activities.Primitives.Activities.PublishEvent"] = typeof(PublishEvent),
        ["Elsa.Activities.Scheduling.Activities.Delay"] = typeof(Delay),
        ["Elsa.Activities.DispatchWorkflow.Runtime.Activities.DispatchWorkflow"] = typeof(DispatchWorkflow),
        ["Elsa.Activities.Http.Activities.HttpEndpoint"] = typeof(HttpEndpoint),
        ["Elsa.Activities.Http.Activities.WriteHttpResponse"] = typeof(WriteHttpResponse),
        ["Elsa.Activities.Http.Activities.SendHttpRequest"] = typeof(SendHttpRequest),
        ["Elsa.Activities.Scheduling.Activities.Timer"] = typeof(Timer),
        ["Elsa.Activities.Scheduling.Activities.Cron"] = typeof(Cron),
    };

    // The declared type keys (an activity's ActivityType constant) a published node carries for these activities.
    private static readonly Dictionary<string, string> Declared = new(StringComparer.Ordinal)
    {
        ["Elsa.Timer"] = "Elsa.Activities.Scheduling.Activities.Timer",
        ["Elsa.Cron"] = "Elsa.Activities.Scheduling.Activities.Cron",
        ["Elsa.Event"] = "Elsa.Activities.Primitives.Activities.Event",
        ["Elsa.PublishEvent"] = "Elsa.Activities.Primitives.Activities.PublishEvent",
        ["Elsa.HttpEndpoint"] = "Elsa.Activities.Http.Activities.HttpEndpoint",
        ["Elsa.DispatchWorkflow"] = "Elsa.Activities.DispatchWorkflow.Runtime.Activities.DispatchWorkflow",
        ["Elsa.RunJavaScript"] = "Elsa.Activities.Scripting.Activities.RunJavaScript",
        [CreateUserTask.ActivityType] = "Elsa.Activities.Primitives.Activities.CreateUserTask",
    };

    /// <summary>
    /// Recognized classic-only Designer activity keys. Log is not one of them: a kernel host runs it as an installed .NET
    /// activity, which writes to the host's logging (spec 1254).
    /// </summary>
    public static IReadOnlyList<string> Unsupported { get; } =
    [
        "Elsa.Activities.Compensation.Activities.CompensationScope",
        "Elsa.Activities.Compensation.Activities.Compensate",
        "Elsa.Activities.Compensation.Activities.Confirm",
        "Elsa.Activities.Bpmn.Activities.BpmnProcess",
        "Elsa.Activities.Bpmn.Activities.BpmnDecision",
        "Elsa.Activities.Bpmn.Activities.RunBpmn",
        "Elsa.Activities.Primitives.Activities.ReadLine",
        "Elsa.Agent.Review.Activities.HumanReview",
        "Elsa.Etl.Workflows.Runtime.Activities.RunEtl",
        "Elsa.Rules.Workflows.Runtime.Activities.RunRules",
    ];

    /// <summary>The designer activities the kernel runs, by catalog type key, to their Native types.</summary>
    public static IReadOnlyDictionary<string, Type> Supported => Runs;

    private static readonly Dictionary<string, Type> IntrinsicTypes = new(StringComparer.Ordinal)
    {
        ["Elsa.SetVariable"] = typeof(SetVariable),
        ["Elsa.SetOutput"] = typeof(SetOutput),
        ["Elsa.SetCorrelationId"] = typeof(SetCorrelationId),
        ["Elsa.SetInstanceName"] = typeof(SetInstanceName),
        ["Elsa.Finish"] = typeof(Finish),
    };

    /// <summary>The engine intrinsics the palette offers, by their intrinsic keys, to the Native types that run them.</summary>
    public static IReadOnlyDictionary<string, Type> Intrinsics => IntrinsicTypes;

    /// <summary>
    /// Whether a key names one of the activities or intrinsics this catalog lists, run or hidden. Any other key the host
    /// runs as an installed .NET activity (<see cref="HostedActivity"/>): one of its own, or Log.
    /// </summary>
    internal static bool IsBuiltIn(string activityType) =>
        Runs.ContainsKey(activityType) || Declared.ContainsKey(activityType) || IntrinsicTypes.ContainsKey(activityType) ||
        Unsupported.Contains(activityType, StringComparer.Ordinal);

    /// <summary>The Native type that runs a designer activity or intrinsic, by its catalog, declared or intrinsic key; a hidden or unknown one is refused, naming the node.</summary>
    public static Type Resolve(string activityType, string node)
    {
        var key = Declared.GetValueOrDefault(activityType) ?? activityType;
        return Runs.TryGetValue(key, out var type) || IntrinsicTypes.TryGetValue(key, out type) ? type : throw new NativeActivityUnsupportedException(node, activityType, Unsupported.Contains(key, StringComparer.Ordinal));
    }
}
