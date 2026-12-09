namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>
/// What a kernel host's foundation runs. A workflow that needs a capability the host lacks is refused where it is mapped
/// (<see cref="NativeExecutableMapper.Map(Elsa.Workflows.Runtime.Core.Models.WorkflowExecutable, KernelHostCapabilities)"/>),
/// so publishing reports it as <c>definition_unsupported</c>, naming the node and what to change.
/// </summary>
/// <param name="Schedules">Schedule actors, which run Timer and Cron triggers.</param>
/// <param name="Timers">Timers, self-sends with a due time, which a Delay waits on.</param>
/// <param name="Children">Child workflows, which a Dispatch Workflow starts, waited or not.</param>
/// <param name="HttpWaits">
/// An HTTP edge that serves wait routes: requests to an HttpEndpoint a running workflow waits at. Without them only an
/// HttpEndpoint that starts a run is served, and any other is refused.
/// </param>
/// <param name="SelfSends">
/// Self-sends, with which a turn that reaches the activity cap continues in the next. The host sets
/// <c>NativeExecutionOptions.SelfSends</c> from it: without them the Native model runs a burst on to its next wait, within its
/// bounds, past which the workflow faults (<c>native.burst.limit</c>).
/// </param>
public sealed record KernelHostCapabilities(bool Schedules = true, bool Timers = true, bool Children = true, bool SelfSends = true,
    bool HttpWaits = true)
{
    /// <summary>A host whose foundation runs the complete built-in workflow capability set.</summary>
    public static KernelHostCapabilities All { get; } = new();

    /// <summary>Whether this shell serves authored HTTP endpoints.</summary>
    public bool HttpEndpoints { get; init; } = true;

    /// <summary>Whether the shell composes the exact decision execution port.</summary>
    public bool Decisions { get; init; }

    /// <summary>Whether this shell serves durable Actor user task waits and responses.</summary>
    public bool UserTaskWaits { get; init; }

    /// <summary>
    /// The installed .NET activities this shell runs, which refuse one it does not; null where mapping only reconstructs a
    /// workflow published before, whose installed activities were checked when it was published.
    /// </summary>
    internal InstalledActivities? HostedActivities { get; init; }

    /// <summary>The portable languages installed in this shell. Null permits reconstructing material without admission.</summary>
    internal Func<string, bool>? SupportsExpressionLanguage { get; init; }

    /// <summary>
    /// Whether a Run JavaScript script reads or writes workflow variables. A Native script runs with no variable session, so
    /// one that does is refused (#5888); null where the shell composes no script analyzer, or where mapping only
    /// reconstructs a workflow published before.
    /// </summary>
    internal Func<string, bool>? ScriptUsesVariables { get; init; }

    /// <summary>
    /// These capabilities for a slot that is already published: without the installed-activity and script checks, which ran
    /// when it was published. A shell restores its publications before its startup tasks fill the type registry the
    /// installed-activity check reads, so that check would refuse them all after a restart. An installed activity that has
    /// gone since faults when it runs.
    /// </summary>
    internal KernelHostCapabilities Published => HostedActivities is null && ScriptUsesVariables is null
        ? this
        : this with { HostedActivities = null, ScriptUsesVariables = null };

    /// <summary>Why a Run JavaScript whose script reads or writes workflow variables is refused.</summary>
    public const string ScriptVariablesUnavailable =
        "Run JavaScript can't read or write workflow variables on this host yet. Pass the values the script needs through its Arguments (args), and use its Result instead of writing a variable.";

    /// <summary>Why a Timer or Cron is refused on a host without schedule actors.</summary>
    public const string SchedulesUnavailable =
        "Timer and Cron triggers don't run on this host yet. Remove the Timer or Cron, or start the workflow from an HTTP endpoint, an event or a Dispatch.";

    /// <summary>Why a Delay is refused on a host without timers.</summary>
    public const string DelayUnavailable =
        "Delay doesn't run on this host yet. Remove it, or wait for an event or an HTTP request instead.";

    /// <summary>Why a Dispatch Workflow is refused on a host without child workflows.</summary>
    public const string DispatchUnavailable =
        "Dispatch Workflow doesn't run on this host yet. Remove it, or start the other workflow from an HTTP endpoint or an event.";

    /// <summary>
    /// Why an HTTP Endpoint that waits is refused on a host whose edge serves no wait routes: one anywhere but where the
    /// workflow begins, or one there whose start-a-workflow option is off.
    /// </summary>
    public const string HttpWaitUnavailable =
        "An HTTP Endpoint that waits for a request doesn't run on this host yet: only one that starts the workflow does. " +
        "Turn on its start-a-workflow option and put it where the workflow begins, or wait for an event instead.";

    /// <summary>The first node of <paramref name="workflow"/>, by id, that needs what this host lacks, with why; or null.</summary>
    internal (string Node, string Reason)? Refusal(Kernel.Native.Workflow workflow)
    {
        var starts = Kernel.Native.NativeStartTriggers.StartEndpoints(workflow).ToHashSet();
        foreach (var node in workflow.Nodes.Values.OrderBy(node => node.Id, StringComparer.Ordinal))
        {
            var activity = node.Type;
            if (node.Hosted is { } hosted && HostedActivities?.Refusal(hosted.Activity) is { } refused) return (node.Id, refused);
            if (activity == typeof(Kernel.Native.RunJavaScript) && ScriptUsesVariables is { } usesVariables &&
                node.Inputs.GetValueOrDefault("Script") is Kernel.Native.LiteralBinding { Value: System.Text.Json.Nodes.JsonValue script } &&
                script.TryGetValue<string>(out var source) && usesVariables(source))
                return (node.Id, ScriptVariablesUnavailable);
            var reason = !Schedules && (activity == typeof(Kernel.Native.Timer) || activity == typeof(Kernel.Native.Cron)) ? SchedulesUnavailable :
                !Timers && activity == typeof(Kernel.Native.Delay) ? DelayUnavailable :
                !Children && activity == typeof(Kernel.Native.DispatchWorkflow) ? DispatchUnavailable :
                !Decisions && activity == typeof(Kernel.Native.EvaluateDecision) ? "Select Actor Decision Workflows on this shell to use Evaluate Decision." :
                !UserTaskWaits && activity == typeof(Kernel.Native.CreateUserTask) ? "This shell must serve Actor User Tasks to create a user task or form wait." : null;
            if (reason is not null) return (node.Id, reason);
            if (activity != typeof(Kernel.Native.HttpEndpoint)) continue;
            if (!HttpEndpoints)
                return (node.Id, "Select Kernel Activities HTTP on the shell to use HTTP Endpoint.");
            if (starts.Contains(node)) continue;
            if (!HttpWaits) return (node.Id, HttpWaitUnavailable);
            if (node.Inputs.GetValueOrDefault("Path") is not Kernel.Native.LiteralBinding { Value: not null })
                return (node.Id, "An HTTP Endpoint that waits needs a route template the host can publish. Set a literal Path and bind its parameters through Route values.");
            if (node.Inputs.GetValueOrDefault("Method") is { } method && method is not Kernel.Native.LiteralBinding { Value: not null })
                return (node.Id, "An HTTP Endpoint that waits needs an HTTP method the host can publish. Select one literal method.");
        }
        return null;
    }
}
