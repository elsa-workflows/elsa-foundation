using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Kernel.Foundation.Contracts;

namespace Kernel.Native;

/// <summary>A bound input. Leaf inputs are materialized once per activation; composites are activated per callback.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class InputAttribute : Attribute;

/// <summary>
/// The activity has no effect outside the workflow's own state other than console output, never waits, and completes in
/// the burst that starts it, once its children have completed. A workflow made only of such activities with literal
/// inputs ends in its first burst with nothing sent, and running that burst twice is harmless. A host may therefore run
/// it before the run is recorded. Do not mark an activity that sends, publishes, calls out, schedules, loops or waits.
/// This is narrower than <c>SideEffectProfile.ReplaySafe</c> on a designed activity, which also covers loops and
/// branching and says nothing about waiting or about ending in one burst.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class EffectFreeAttribute : Attribute;

/// <summary>
/// The activity waits on a timer of the workflow itself and does nothing else: it suspends on a
/// <c>TimerTrigger</c>, which becomes a message to the workflow with a due time, and completes when that message
/// arrives. A first burst that reaches it ends there, and the timer is a row of the commit that records the burst. A
/// host may therefore run such a burst before the run is recorded, as for <see cref="EffectFreeAttribute"/>, when it
/// commits the burst with its timer before it answers. Do not mark an activity that waits on anything else (an event,
/// a job, a child, a schedule that fires again) or that does more than wait.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class TimerWaitAttribute : Attribute;

/// <summary>Elsa 4's background placement: the leaf runs as a background job (the kernel's <c>StartJob</c>), not inside the turn.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class BackgroundAttribute : Attribute
{
    /// <summary>The input whose time span is the job's timeout (the <c>StartJob</c> deadline), when the node sets no timeout itself.</summary>
    public string? TimeoutInput { get; init; }

    /// <summary>The job's timeout when <see cref="TimeoutInput"/> is unbound or not positive, in milliseconds; 0 for none.</summary>
    public long DefaultTimeoutMilliseconds { get; init; }

    /// <summary>The outcome the activity completes on when its job's deadline passes; without one, the deadline faults it.</summary>
    public string? TimeoutOutcome { get; init; }
}

/// <summary>How a background activity's timeout input reads: one rule for the activity and for its job's deadline.</summary>
public static class ActivityTimeouts
{
    /// <summary>The longest timeout an input may give: one day.</summary>
    public static readonly TimeSpan MaxTimeout = TimeSpan.FromDays(1);

    /// <summary>
    /// A timeout as milliseconds (a number, or a string of one) or a time span (<c>c</c> format with a colon, as
    /// <c>00:00:30</c>, or ISO 8601, as <c>PT30S</c>), positive and at most <paramref name="max"/>; null for an unbound one.
    /// False for anything else. A number is read by its JSON kind, whatever CLR value an expression put behind it.
    /// </summary>
    public static bool TryParse(JsonNode? value, TimeSpan max, out TimeSpan? timeout)
    {
        timeout = null;
        if (value is null) return true;
        if (value is not JsonValue scalar) return false;
        var text = scalar.GetValueKind() switch
        {
            System.Text.Json.JsonValueKind.Number => scalar.ToJsonString(),
            System.Text.Json.JsonValueKind.String => scalar.TryGetValue<string>(out var s) ? s : null,
            _ => null,
        };
        if (text is null) return false;
        TimeSpan span;
        if (double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var milliseconds))
        {
            // Refused before the conversion, which overflows on a large negative number.
            if (!double.IsFinite(milliseconds) || milliseconds <= 0 || milliseconds > max.TotalMilliseconds) return false;
            span = TimeSpan.FromMilliseconds(milliseconds);
        }
        else if (!(text.Contains(':') && TimeSpan.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out span)) && !TryIso(text, out span)) return false;
        if (span <= TimeSpan.Zero || span > max) return false;
        timeout = span;
        return true;

        static bool TryIso(string text, out TimeSpan span)
        {
            try { span = System.Xml.XmlConvert.ToTimeSpan(text); return true; }
            // A duration too long for a TimeSpan is refused as a malformed one is.
            catch (Exception refused) when (refused is FormatException or OverflowException) { span = default; return false; }
        }
    }
}

/// <summary>Elsa 4's side-effect profile External: an attempt is not safe to replay. In Durable mode it is committed before it runs.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class ExternalAttribute : Attribute;

// ---- transitions, triggers, effects --------------------------------------------------------------------------------

public enum TransitionKind { Complete, Suspend, Fault, Cancel }

public sealed record ActivityFault(string Code, string Message)
{
    /// <summary>The classification an authored <c>Fault</c> gives the fault, as the old core records it; null otherwise.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Category { get; init; }

    /// <summary>The family an authored <c>Fault</c> names for the fault, as the old core records it; null otherwise.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? FaultType { get; init; }
}

/// <summary>What a suspended activity waits for. The model turns each into a kernel registration.</summary>
public abstract record Trigger;
/// <summary>A subscription. A correlation id narrows it (spec 1259); <see cref="ExpiresAt"/> (Unix ms) is a match deadline.</summary>
public sealed record EventTrigger(string Name) : Trigger
{
    public string? CorrelationId { get; init; }
    public long? ExpiresAt { get; init; }
}
internal sealed record KeyTrigger(string Key, string? MatchStamp, bool AllowsTestDelivery, bool TracksResumption,
    DateTimeOffset? MatchDeadline = null) : Trigger;
internal sealed record RegisteredWorkTrigger(string Name, JsonNode? Arguments, TimeSpan? Timeout, string? OpeningWaitPrefix = null) : Trigger;
public sealed record TimerTrigger(long Milliseconds) : Trigger
{
    internal long? DueAt { get; init; }
}
/// <summary>
/// A child start and the message of its end. The child gets <see cref="CorrelationId"/>, or the parent's when it is null.
/// The child is the parent's own: it is cancelled with the parent, and with the activity that waits for it.
/// </summary>
public sealed record ChildTrigger(string Workflow, JsonNode? Input, string Mode) : Trigger
{
    public string? CorrelationId { get; init; }
    internal string? ReferenceInput { get; init; }
}
public sealed record HttpTrigger(string Method, string Path, bool Resolved = false) : Trigger
{
    internal string? CanonicalTemplate { get; init; }
}

/// <summary>What an activity does to the world besides its result. The model turns each into a kernel call.</summary>
public abstract record Effect;
/// <summary>The kernel's publish; a local one stays in the instance. A correlation id narrows who hears it (spec 1259).</summary>
public sealed record PublishEffect(string Event, JsonNode? Payload) : Effect
{
    public string? CorrelationId { get; init; }
    public bool Local { get; init; }
}
internal sealed record PublishKeyEffect(string Key, JsonNode? Payload, bool LocalOnly = false) : Effect;
/// <summary>A detached start. The child gets <see cref="CorrelationId"/>, or the parent's when it is null.</summary>
public sealed record DispatchEffect(string Workflow, JsonNode? Input, string Mode) : Effect
{
    public string? CorrelationId { get; init; }
    internal string? ReferenceInput { get; init; }
    internal string? RunIdResultMember { get; init; }
}
internal sealed record RegisteredResponseEffect(JsonNode? Item) : Effect;
internal sealed record DetachedRegisteredWorkEffect(string Name, JsonNode? Arguments) : Effect;
public sealed record EmitEffect(string Channel, JsonNode? Item) : Effect;                 // live, not durable: the kernel's Emit

/// <summary>
/// The exit a graph <c>Complete</c> sends: the model completes the leaf without telling its parent, and its nearest
/// enclosing GraphActivity takes the exit, ending the rest of its body. Only a completion carries it; nothing between the
/// leaf and the boundary sees it.
/// </summary>
/// <param name="Outcomes">The boundary outcomes it names, by reference key, or by name when computed; at least one.</param>
/// <param name="Computed">For a computed outcome (spec 1248): the value's JSON text and the Complete's name, for the boundary's fault.</param>
public sealed record ExitEffect(IReadOnlyList<string> Outcomes, ComputedExit? Computed = null) : Effect;

/// <summary>What a Complete computed, as its boundary names it in a fault: the value's JSON text and the Complete's name.</summary>
public sealed record ComputedExit(string Value, string Complete);

/// <summary>
/// An effect on the outside world that is not replay-safe, performed by the host (round 5 C). <see cref="Key"/> is the
/// effect key the activity put where the receiver looks for a repeat: an HTTP request's <c>Idempotency-Key</c> header,
/// an email's <c>Message-ID</c>. The activity derives it from <see cref="ActivityContext.EffectKey"/>; the host sends it
/// as it is. It runs at least once: whether a repeat is dropped is the receiver's business.
/// </summary>
public abstract record OutboundEffect : Effect
{
    public abstract string Key { get; }
}

public sealed record OutboundHttpRequest(string Method, string Url, JsonNode? Body, IReadOnlyDictionary<string, string> Headers);
public sealed record HttpSendEffect(OutboundHttpRequest Request) : OutboundEffect
{
    public override string Key => Request.Headers["Idempotency-Key"];
}

public sealed record OutboundEmail(string To, string Subject, string Body, string MessageId);
public sealed record EmailSendEffect(OutboundEmail Mail) : OutboundEffect
{
    public override string Key => Mail.MessageId;
}

/// <summary>The closed set of what an activation can end in. Not generic: the typed result is serialized by the helper.</summary>
/// <param name="Outcomes">
/// The outcomes a completion selects when that is not just <paramref name="Outcome"/>: several, or none (an explicitly empty
/// selection, which follows no connection). <paramref name="Outcome"/> is then the first, or Done when there is none, for a
/// composite that reads one outcome; one that routes, such as the Flowchart, reads <see cref="Selection"/>.
/// </param>
public sealed record Transition(
    TransitionKind Kind, JsonNode? Result = null, string Outcome = "Done", ActivityFault? Fault = null, JsonNode? State = null,
    IReadOnlyList<Trigger>? Triggers = null, IReadOnlyList<Effect>? Effects = null, IReadOnlyList<string>? Outcomes = null)
{
    internal bool HasExplicitNullResult { get; init; }

    public Transition With(params Effect[] effects) => this with { Effects = [.. Effects ?? [], .. effects] };

    /// <summary>Every outcome the completion selects, in order.</summary>
    public IReadOnlyList<string> Selection => Outcomes ?? [Outcome];

    /// <summary>A completion that selects <paramref name="outcomes"/>: one, several, or none.</summary>
    public static Transition Selecting(JsonNode? result, IReadOnlyList<string> outcomes)
    {
        // A name selected twice is followed once; the flowchart refuses a duplicate.
        string[] distinct = [.. outcomes.Distinct(StringComparer.Ordinal)];
        return new(TransitionKind.Complete, result, distinct.Length > 0 ? distinct[0] : "Done", Outcomes: distinct.Length == 1 ? null : distinct);
    }
}

public readonly record struct Unit;

// ---- contexts ------------------------------------------------------------------------------------------------------

public class ActivityContext
{
    internal ActivityContext(ActorRef instance, string frame, string node, int attempt, CancellationToken cancellationToken, string iterationPath, string effectKey)
        : this(instance, frame, node, attempt, cancellationToken, null, null, iterationPath, effectKey) { }

    internal ActivityContext(ActorRef instance, string frame, string node, int attempt, CancellationToken cancellationToken, string? operationKey, string? recoverySource, string iterationPath, string effectKey)
        => (Instance, FrameId, NodeId, Attempt, CancellationToken, OperationKey, RecoverySource, IterationPath, EffectKey) =
            (instance, frame, node, attempt, cancellationToken, operationKey ?? frame, recoverySource, iterationPath, effectKey);

    internal string? JobTenant { get; init; }
    /// <summary>The tenant the foundation admitted the instance under, in a turn; null where the turn has none (#6396).</summary>
    internal string? Tenant { get; init; }
    internal string OperationKey { get; }
    internal string? RecoverySource { get; }
    internal TextWriter? ConsoleOutput { get; init; }
    public ActorRef Instance { get; }
    public string FrameId { get; }
    public string NodeId { get; }
    /// <summary>The committed attempt of an External activity in Durable mode; 0 otherwise. It takes no other value.</summary>
    public int Attempt { get; }
    /// <summary>
    /// Which activation of this node this is within the instance (round 5 C): the iteration numbers of the repeating
    /// scopes that enclose it, root first, each from the enclosing activity's committed state
    /// by its execution model, plus a retry generation for a retried activity;
    /// the root path when nothing repeats it.
    /// </summary>
    public string IterationPath { get; }
    /// <summary>
    /// The stable key of this attempt's external effect (instance, node,
    /// iteration path, attempt): the same string whenever this logical activation runs, on whichever owner and however a
    /// replay orders the agenda, and a different one for any other activation of this or another node. What an activity
    /// hands a partner so that the partner can drop a repeat; the kernel itself drops nothing.
    /// </summary>
    public string EffectKey { get; }
    public CancellationToken CancellationToken { get; }

    /// <summary>The host's outbound HTTP, for an activity that runs as a background job; null where the host composes none.</summary>
    public NativeHttpOptions? Http { get; internal init; }

    /// <summary>The host's script engine, for <c>RunJavaScript</c>; null where the host composes none.</summary>
    public INativeScripts? Scripts { get; internal init; }

    /// <summary>
    /// The workflow state this step's script may read and write (#6792, spec 1264): the variables visible where it runs,
    /// the workflow's outputs, its correlation id and its instance name. Its writes apply in the step's own commit. Null
    /// for a node whose script uses no workflow state, and for any other activity.
    /// </summary>
    /// <remarks>
    /// Interim piece of ADR 0101 slice 3 (#6779): the contract there names no variable surface for a leaf, and removes
    /// <see cref="Scripts"/> from the context. Slice 3 decides where this goes when Run JavaScript becomes its module class.
    /// </remarks>
    public INativeStepState? StepState { get; internal init; }

    /// <summary>The workflow's <see cref="Workflow.UndefinedAsNull"/>, which <c>RunJavaScript</c> passes to <see cref="Scripts"/>.</summary>
    public bool UndefinedAsNull { get; internal init; }

    /// <summary>The workflow's <see cref="Workflow.DefaultOnNull"/>, which a hosted activity's inputs are admitted under.</summary>
    public bool DefaultOnNull { get; internal init; }

    internal Action<NativeWarning>? OnWarning { get; init; }

    /// <summary>
    /// Records a warning on this step's execution (#6795): it changes nothing and refuses nothing, and a run read returns
    /// it with the step. It must carry no value; its message and details name inputs, variables and paths only.
    /// </summary>
    public void Warn(NativeWarning warning) => OnWarning?.Invoke(warning);

    internal ExactWorkflowStart? ExactStart { get; init; }

    internal Func<NativeHostedCall, CancellationToken, ValueTask<Transition>>? RunRegisteredLeaf { get; init; }
}

/// <summary>
/// One run of a hosted activity: the host's key for it, its inputs by key, and where it runs. <see cref="Node"/> with
/// <see cref="IterationPath"/> names this occurrence of the node however a replay numbers its frames, and
/// <see cref="EffectKey"/> is the same whenever this activation runs again, so the activity can hand it to a partner to
/// drop a repeat.
/// </summary>
public sealed record NativeHostedCall(string Activity, JsonObject Inputs, string Instance, string Frame, string Node, int Attempt, string EffectKey,
    string IterationPath = "")
{
    internal Func<IServiceProvider, object>? CreateActivity { get; init; }
    internal string? KeyPrefix { get; init; }
    internal IReadOnlyList<string> WorkflowReferenceInputs { get; init; } = [];
    internal RegisteredWaitCallback? WaitCallback { get; init; }
    internal ExactWorkflowStart? ExactStart { get; init; }
    // Private to the existing script integration. The model creates state from the node's pinned script plan.
    internal INativeStepState? ScriptState { get; init; }
    internal INativeStepState? ActivationWorkflowState { get; init; }
    internal bool UsesScripts { get; init; }
    internal bool UsesDecisions { get; init; }
    internal INativeScripts? ScriptEvaluator { get; init; }


    /// <summary>The activity version pinned by the executable, if it was admitted through the registry.</summary>
    public string? PinnedVersion { get; init; }

    /// <summary>The workflow's <see cref="ActivityContext.UndefinedAsNull"/>, for an activity that evaluates a script itself.</summary>
    public bool UndefinedAsNull { get; init; }

    /// <summary>
    /// The workflow's DefaultOnNull policy (spec 1232, #6794): a null for an input that does not accept null takes the
    /// input type's default where it has one, and otherwise the activity faults with <c>VF-ACT-004</c> before it runs.
    /// </summary>
    public bool DefaultOnNull { get; init; }

    /// <summary>The inputs whose value is protected: a warning about one names the input, never a member below it.</summary>
    public IReadOnlyList<string> ProtectedInputs { get; init; } = [];

    /// <summary>Records a warning on this step's execution (#6795).</summary>
    public Action<NativeWarning>? Warn { get; init; }

    /// <summary>
    /// The tenant the foundation admitted the instance under, or null where the turn has none (#6396). A host applies a
    /// tenant's connections only to a run of that tenant.
    /// </summary>
    public string? Tenant { get; init; }

    /// <summary>
    /// The secret references bound to the activity's credential inputs, by input key (spec 1263). Never a value: the host
    /// resolves each one when it runs the activity, and none is in <see cref="Inputs"/>.
    /// </summary>
    internal IReadOnlyDictionary<string, NativeSecretReference> Secrets { get; init; } = new Dictionary<string, NativeSecretReference>(StringComparer.Ordinal);
}

// A null state denotes the first invocation. A suspended invocation stores a versioned state envelope.
internal sealed record RegisteredWaitCallback(JsonNode? State, JsonNode? Payload, bool IsTriggerDelivery = false,
    bool ReadVersionZeroState = false, bool Cancelled = false);

/// <summary>A stored secret, by its name and optional type and scope; never its value (spec 1263). The tenant is the run's.</summary>
/// <remarks>Internal: a stop-gap on the installed-activity bridge, which ADR 0101 slice 3 replaces.</remarks>
internal sealed record NativeSecretReference(string Name, string? TypeName = null, string? Scope = null);

/// <summary>
/// An installed activity's background placement (spec 1263): it runs as a background job, as an activity with
/// <see cref="BackgroundAttribute"/> does, with the same timeout rule. All null and 0 for a node an author placed in the
/// background whose activity declares no placement: no deadline. Internal, as <see cref="NativeSecretReference"/> is.
/// </summary>
internal sealed record NativeBackgroundPlacement(string? TimeoutInput = null, long DefaultTimeoutMilliseconds = 0, string? TimeoutOutcome = null);

/// <summary>
/// A warning a step raised (#6795), recorded on its execution: a stable code, a message that carries no value, whether it
/// is only information, and details such as the input, variable or path it names.
/// </summary>
public sealed record NativeWarning(string Code, string Message, bool Information = false, IReadOnlyDictionary<string, string>? Details = null);

/// <summary>A required result projection, where an empty path names the whole result.</summary>
internal sealed record RequiredResultPath(string Path, bool IsNullable);

/// <summary>A .NET activity a host or module installs, as a node names it.</summary>
/// <param name="Activity">The host's key for the activity.</param>
/// <param name="External">Whether a run is unsafe to replay; in Durable mode its attempt is committed before it runs.</param>
internal sealed record HostedActivityRef(string Activity, bool External = true)
{
    internal Func<IServiceProvider, object>? CreateActivity { get; init; }
    internal bool Waiting { get; init; }
    internal bool ReadsVersionZeroWaitState { get; init; }
    internal bool PublishStart { get; init; }
    internal string? KeyPrefix { get; init; }
    internal IReadOnlyList<string> WorkflowReferenceInputs { get; init; } = [];
    internal IReadOnlyList<string>? PreserveAbsentCaptures { get; init; }
    internal bool AccessesWorkflowState { get; init; }
    internal bool UsesScripts { get; init; }
    internal bool UsesDecisions { get; init; }

    // A module migration can preserve the discriminator of frames already committed by its Native implementation.
    internal string? PersistedFrameType { get; init; }

    public string? PinnedVersion { get; init; }

    /// <summary>The outcomes the node's pinned contract declares; a completion on any other faults. Empty to allow any.</summary>
    public IReadOnlyList<string> Outcomes { get; init; } = [];

    /// <summary>Whether the pinned contract requires a result; a completion without one faults.</summary>
    public bool ResultRequired { get; init; }

    /// <summary>The paths kept in recovery material, in the existing string format.</summary>
    public IReadOnlyList<string> RequiredPaths => RequiredResultPaths.Select(path => path.Path).ToArray();

    internal IReadOnlyList<RequiredResultPath> RequiredResultPaths { get; init; } = [];

    /// <summary>The inputs whose binding carries a protected value, in order; null when none does.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? ProtectedInputs { get; init; }

    /// <summary>The secret references bound to credential inputs, by input key (spec 1263); null when none is.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, NativeSecretReference>? Secrets { get; init; }

    /// <summary>The background placement the node runs with (spec 1263); null when it runs inside the turn.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public NativeBackgroundPlacement? Background { get; init; }

    public bool Equals(HostedActivityRef? other) => other is not null && Activity == other.Activity && External == other.External &&
        PinnedVersion == other.PinnedVersion && ResultRequired == other.ResultRequired && Outcomes.SequenceEqual(other.Outcomes, StringComparer.Ordinal) &&
        RequiredResultPaths.SequenceEqual(other.RequiredResultPaths) &&
        (ProtectedInputs ?? []).SequenceEqual(other.ProtectedInputs ?? [], StringComparer.Ordinal) &&
        Background == other.Background && PersistedFrameType == other.PersistedFrameType &&
        Waiting == other.Waiting && ReadsVersionZeroWaitState == other.ReadsVersionZeroWaitState &&
        PublishStart == other.PublishStart && KeyPrefix == other.KeyPrefix &&
        WorkflowReferenceInputs.SequenceEqual(other.WorkflowReferenceInputs, StringComparer.Ordinal) &&
        AccessesWorkflowState == other.AccessesWorkflowState && UsesScripts == other.UsesScripts && UsesDecisions == other.UsesDecisions &&
        SameSecrets(Secrets, other.Secrets);

    private static bool SameSecrets(IReadOnlyDictionary<string, NativeSecretReference>? left, IReadOnlyDictionary<string, NativeSecretReference>? right) =>
        (left?.Count ?? 0) == (right?.Count ?? 0) &&
        (left ?? new Dictionary<string, NativeSecretReference>()).All(pair => right!.TryGetValue(pair.Key, out var other) && pair.Value == other);

    public override int GetHashCode() => HashCode.Combine(Activity, External, PinnedVersion, ResultRequired, Outcomes.Count,
        AccessesWorkflowState, UsesScripts, UsesDecisions);
}

/// <summary>
/// Executes the bound leaf in the host's scope. The model owns input evaluation and checks the transition it receives.
/// </summary>
internal static class RegisteredLeaf
{
    internal static async ValueTask<Transition> ExecuteAsync(HostedActivityRef leaf, JsonObject inputs, ActivityContext context,
        RegisteredWaitCallback? waitCallback = null)
    {
        var activity = leaf.Activity;
        if (context.RunRegisteredLeaf is not { } runInScope)
            return Fault("hosted.unavailable", $"This host runs no installed .NET activities, so '{activity}' cannot run.");
        if (leaf.AccessesWorkflowState && context.StepState is null)
            return Fault("workflow.state.refused", "Workflow state requires a recorded inline invocation outside a closed reusable graph.");
        Transition transition;
        try
        {
            transition = await runInScope(new NativeHostedCall(activity, (JsonObject)inputs.DeepClone(), context.Instance.Id, context.FrameId,
                context.NodeId, context.Attempt, context.EffectKey, context.IterationPath)
            {
                PinnedVersion = leaf.PinnedVersion,
                CreateActivity = leaf.CreateActivity,
                KeyPrefix = leaf.KeyPrefix,
                WorkflowReferenceInputs = leaf.WorkflowReferenceInputs,
                WaitCallback = waitCallback,
                ExactStart = context.ExactStart,
                ScriptState = leaf.AccessesWorkflowState ? null : context.StepState,
                ActivationWorkflowState = leaf.AccessesWorkflowState ? context.StepState : null,
                UsesScripts = leaf.UsesScripts,
                UsesDecisions = leaf.UsesDecisions,
                ScriptEvaluator = context.Scripts,
                UndefinedAsNull = context.UndefinedAsNull,
                DefaultOnNull = context.DefaultOnNull,
                ProtectedInputs = leaf.ProtectedInputs ?? [],
                Warn = context.Warn,
                // A background job's context carries the job's tenant, a turn's the instance's (spec 1263).
                Tenant = context.Tenant ?? context.JobTenant,
                Secrets = leaf.Secrets ?? new Dictionary<string, NativeSecretReference>(StringComparer.Ordinal)
            }, context.CancellationToken);
        }
        // A cancelled turn is abandoned; anything else the activity or its host throws faults the activity, as RunJavaScript's does.
        catch (Exception) when (context.CancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            var cause = error is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : error;
            var message = cause.GetType().FullName + ": " + cause.Message;
            return Fault("exception", message[..Math.Min(message.Length, 2048)]);
        }
        if (waitCallback?.Cancelled == true)
            return transition.Kind == TransitionKind.Complete &&
                (transition.Effects ?? []).All(effect => effect is PublishKeyEffect or DetachedRegisteredWorkEffect)
                ? transition
                : transition.Fault is not null ? transition : Fault("hosted.cancel-effects-invalid", "A cancellation notice may publish or request detached work.");
        if (transition.Effects is { Count: > 0 } effects)
        {
            // The boundary owns the exit's outcome and output. A legacy CLR descriptor can require a normal leaf
            // result, but the activity ending a graph body does not take a normal local completion.
            if (transition.Kind == TransitionKind.Complete && leaf.Background is null && !leaf.AccessesWorkflowState &&
                effects is [ExitEffect { Outcomes.Count: > 0 }])
                return transition;
            if (leaf.Background is not null || leaf.AccessesWorkflowState ||
                transition.Kind is not (TransitionKind.Complete or TransitionKind.Suspend) ||
                effects.Any(effect => effect is not (PublishKeyEffect or RegisteredResponseEffect or DetachedRegisteredWorkEffect or
                    DispatchEffect { ReferenceInput: not null })))
                return Fault("hosted.transition-invalid", $"The host answered '{activity}' with effects that cannot run in this activation.");
        }
        if (transition.Kind == TransitionKind.Suspend)
            return leaf.Waiting && waitCallback is not null && transition.Triggers is { Count: > 0 }
                ? transition
                : Fault("hosted.suspend-unsupported", $"'{activity}' did not return a supported waiting activation.");
        if (transition.Kind is TransitionKind.Fault or TransitionKind.Cancel && transition.Fault is null)
            return Fault("hosted.transition-invalid", $"The host answered '{activity}' with a {transition.Kind} that names no fault.");
        if (transition.Kind != TransitionKind.Complete) return transition;
        if (leaf.Outcomes.Count > 0 && transition.Selection.Any(outcome => !leaf.Outcomes.Contains(outcome, StringComparer.Ordinal)))
            return Fault("hosted.outcome-undeclared",
                $"'{activity}' finished on an undeclared outcome. It declares: {string.Join(", ", leaf.Outcomes)}.");
        if (leaf.ResultRequired && transition.Result is null && !transition.HasExplicitNullResult)
            return Fault("hosted.result-missing", $"'{activity}' finished without the result it declares as required.");
        if (leaf.RequiredResultPaths.FirstOrDefault(path => !HasRequiredResult(transition, path)) is { } missing)
            return Fault("hosted.result-missing", $"'{activity}' finished without its required result at '{missing.Path}'.");
        return transition;
    }

    private static bool HasRequiredResult(Transition completion, RequiredResultPath required) => required.Path.Length == 0
        ? completion.Result is not null || required.IsNullable && completion.HasExplicitNullResult
        : completion.Effects?.OfType<DispatchEffect>().Any(effect => effect.RunIdResultMember == required.Path) == true ||
          Values.TryPath(completion.Result, required.Path, out var value) && (value is not null || required.IsNullable);

    private static Transition Fault(string code, string message) => new(TransitionKind.Fault, Fault: new ActivityFault(code, message));
}

/// <summary>
/// The host's script engine for <c>RunJavaScript</c>: it runs a program that sees its arguments as <c>args</c>, a
/// writable local copy (spec 1228), and returns the program's result and its outcome selection on separate channels
/// (spec 1208 FR-007): only a returned <c>complete(result, outcomes)</c> selects, and any other returned value is the
/// result alone. The host bounds its time, statements and recursion, as the old core's evaluator does. It reads workflow
/// state only through the step state it is given, whose writes the engine applies with the step's commit, so a run
/// inside the turn is safe to repeat. While the token is cancelled, any exception it throws
/// abandons the turn (an engine's own cancellation exception included). An invalid completion value throws
/// <see cref="NativeScriptCompletionException"/>; any other exception faults the activity. With <c>undefinedAsNull</c>,
/// the workflow's policy (<see cref="Workflow.UndefinedAsNull"/>), an <c>undefined</c> member of the result is null;
/// without it the member is dropped.
/// </summary>
public interface INativeScripts
{
    ValueTask<NativeScriptResult> EvaluateAsync(string script, JsonObject arguments, bool undefinedAsNull, CancellationToken cancellationToken);

    /// <summary>
    /// Runs a program that may also read and write the step's workflow state through <paramref name="state"/> (#6792,
    /// spec 1264). An engine that serves no workflow state runs the program without it.
    /// </summary>
    /// <remarks>Interim piece of ADR 0101 slice 3 (#6779); see <see cref="ActivityContext.StepState"/>.</remarks>
    ValueTask<NativeScriptResult> EvaluateAsync(string script, JsonObject arguments, bool undefinedAsNull, INativeStepState? state, CancellationToken cancellationToken) =>
        EvaluateAsync(script, arguments, undefinedAsNull, cancellationToken);
}

/// <summary>
/// The workflow state one script step sees (#6792, spec 1264; ADR 0090 kept by ADR 0099). Reads give the committed value
/// of the variable visible where the step runs, nearest scope first, or what this step already wrote. Writes are kept by
/// the engine and applied in the step's own commit, before its captures, with the variable's null contract and the node's
/// lost-update mode; a step that faults or is cancelled applies none. Names are the author's.
/// </summary>
/// <remarks>Interim piece of ADR 0101 slice 3 (#6779): slice 3 owns the final shape of this surface.</remarks>
public interface INativeStepState
{
    /// <summary>The fault of a script that writes a variable it may not, or reads one this host refuses.</summary>
    const string RefusedCode = "javascript.variable.refused";

    /// <summary>The variables the script may read, nearest scope first, each name once.</summary>
    IReadOnlyList<string> VariableNames { get; }

    /// <summary>Reads one variable. A refused read is kept by the engine, which faults the step even if the script catches it.</summary>
    NativeVariableRead ReadVariable(string name);

    /// <summary>Whether the variable is read-only to the script: a loop's item or index.</summary>
    bool IsReadOnly(string name);

    /// <summary>Writes a variable's whole value; throws <see cref="NativeScriptCompletionException"/> for a name the script may not write.</summary>
    void WriteVariable(string name, JsonNode? value);

    /// <summary>A workflow output: one this step set, else the committed one.</summary>
    bool TryGetOutput(string name, out JsonNode? value);

    /// <summary>Sets a workflow output (in a reusable activity's body, the activity's output), as Set Output does.</summary>
    void SetOutput(string name, JsonNode? value);

    /// <summary>The instance's correlation id, as Set Correlation Id sets it; a blank value clears it.</summary>
    string? CorrelationId { get; set; }

    /// <summary>The instance's name, as Set Instance Name sets it; a blank value clears it.</summary>
    string? InstanceName { get; set; }
}

/// <summary>What one read of <see cref="INativeStepState.ReadVariable"/> gave: a value, no such variable, or a refusal.</summary>
/// <remarks>Interim piece of ADR 0101 slice 3 (#6779).</remarks>
public readonly record struct NativeVariableRead(bool Found, JsonNode? Value, string? Refusal = null)
{
    public static NativeVariableRead Missing => default;
    public static NativeVariableRead Present(JsonNode? value) => new(true, value);
    public static NativeVariableRead Refused(string refusal) => new(false, null, refusal);
}

/// <summary>How a script selected its outcomes (spec 1208 FR-001, FR-007).</summary>
public enum NativeScriptSelection
{
    /// <summary>The script returned ordinary data, or <c>complete(result)</c> without outcomes: <c>Done</c>.</summary>
    Unspecified,

    /// <summary>The script returned <c>complete(result, names)</c> with one or more names.</summary>
    Named,

    /// <summary>The script returned <c>complete(result, [])</c>: no outgoing path.</summary>
    Empty,
}

/// <summary>A script's result and its outcome selection; <see cref="Outcomes"/> is empty unless the selection is named.</summary>
public sealed record NativeScriptResult(JsonNode? Value, NativeScriptSelection Selection = NativeScriptSelection.Unspecified, IReadOnlyList<string>? Outcomes = null)
{
    /// <summary>The selected names, distinct and in the order selected.</summary>
    public IReadOnlyList<string> Outcomes { get; init; } = Outcomes ?? [];

    /// <summary>
    /// Whether the script returned a value, JSON <c>null</c> included: a <c>null</c> <see cref="Value"/> is then a returned
    /// <c>null</c>, not <c>undefined</c>. The designer's result writes the one and leaves out the other.
    /// </summary>
    public bool Returned { get; init; }
}

/// <summary>A script returned an invalid completion value (spec 1208 FR-007a, FR-007b); the activity faults with <see cref="Code"/>.</summary>
public sealed class NativeScriptCompletionException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// The fixture host's outbound HTTP transport: the client it sends with, the most response bytes it
/// keeps, and how it turns a Connection name into credential headers, which never sit in the job's stored arguments.
/// The client must not follow redirects or keep cookies (for a <see cref="SocketsHttpHandler"/>: <c>AllowAutoRedirect</c>
/// and <c>UseCookies</c> false): a redirect would carry a Connection's headers to a host the partner names, and a cookie
/// one workflow's partner set would go out with another workflow's request.
/// </summary>
public sealed class NativeHttpOptions
{
    /// <summary>The default for <see cref="MaxResponseBytes"/>: 256 KiB.</summary>
    public const int DefaultMaxResponseBytes = 256 * 1_024;

    public HttpMessageInvoker? Client { get; init; }

    /// <summary>
    /// A client as the activity needs one: it follows no redirect, keeps no cookie, and has no timeout of its own, since the
    /// activity's Timeout and its job's deadline bound each call (an HttpClient's default 100 s would cut a longer one short).
    /// </summary>
    public static HttpClient CreateClient() =>
        new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

    /// <summary>A longer response body completes the activity on its ResponseTooLarge outcome, with no body.</summary>
    public int MaxResponseBytes { get; init; } = DefaultMaxResponseBytes;

    /// <summary>The credential headers for a Connection name, resolved when the job runs.</summary>
    public Func<string, CancellationToken, ValueTask<IReadOnlyDictionary<string, string>>>? Connection { get; init; }

    /// <summary>Applies a bound Connection to the outgoing request in the current job's admitted tenant.</summary>
    public Func<HttpRequestMessage, string, string?, string, CancellationToken, ValueTask<INativeHttpConnectionMask?>>? ApplyConnection { get; init; }
}

/// <summary>Masks credential material from the resulting durable activity data for one HTTP attempt.</summary>
public interface INativeHttpConnectionMask : IDisposable
{
    string Mask(string value);
}

public sealed class StartContext<TTrigger> : ActivityContext
{
    private readonly JsonNode? _trigger;
    internal StartContext(ActivityContext c, bool delivery, JsonNode? trigger) : base(c.Instance, c.FrameId, c.NodeId, c.Attempt, c.CancellationToken, c.OperationKey, c.RecoverySource, c.IterationPath, c.EffectKey)
        => (IsTriggerDelivery, _trigger) = (delivery, trigger);

    /// <summary>This activation is the workflow's start trigger being delivered (an HTTP request, an event).</summary>
    public bool IsTriggerDelivery { get; }

    public bool TryGetTrigger(out TTrigger trigger)
    {
        trigger = IsTriggerDelivery ? Values.To<TTrigger>(_trigger)! : default!;
        return IsTriggerDelivery;
    }
}

public sealed class ResumeContext<TState, TTrigger> : ActivityContext
{
    internal ResumeContext(ActivityContext c, TState state, TTrigger trigger) : base(c.Instance, c.FrameId, c.NodeId, c.Attempt, c.CancellationToken, c.OperationKey, c.RecoverySource, c.IterationPath, c.EffectKey)
        => (State, Trigger) = (state, trigger);

    public TState State { get; }
    public TTrigger Trigger { get; }
}

// ---- base types ----------------------------------------------------------------------------------------------------

public abstract class ActivityBase;

internal interface ILeaf
{
    ValueTask<Transition> ExecuteAsync(ActivityContext context);
}

internal interface IStateful
{
    ValueTask<Transition> StartAsync(ActivityContext context, bool delivery, JsonNode? trigger);
    ValueTask<Transition> ResumeAsync(ActivityContext context, JsonNode? state, JsonNode? trigger);
}

/// <summary>A variable write: an engine intrinsic, as in Elsa 4. The interpreter applies it; nothing executes.</summary>
internal interface IIntrinsic
{
    string Name { get; }
    JsonNode? Value { get; }
}

/// <summary>A leaf activity: one attempt, a closed transition.</summary>
public abstract class Activity<TResult> : ActivityBase, ILeaf
{
    protected abstract ValueTask<Transition> ExecuteAsync(ActivityContext context);
    ValueTask<Transition> ILeaf.ExecuteAsync(ActivityContext context) => ExecuteAsync(context);

    protected static Transition Complete(TResult result, string outcome = "Done") => new(TransitionKind.Complete, Values.From(result), outcome);
    protected static Transition Fault(string code, string message) => new(TransitionKind.Fault, Fault: new ActivityFault(code, message));
    protected static Transition Cancel(string reason) => new(TransitionKind.Cancel, Outcome: "Cancelled", Fault: new ActivityFault("cancelled", reason));
}

public abstract class Activity : Activity<Unit>
{
    protected static Transition Complete(string outcome = "Done") => new(TransitionKind.Complete, null, outcome);
}

/// <summary>An activity that suspends with state and triggers and resumes on a fresh activation.</summary>
public abstract class StatefulActivity<TResult, TState, TTrigger> : ActivityBase, IStateful
{
    protected abstract ValueTask<Transition> ExecuteAsync(StartContext<TTrigger> context);
    protected abstract ValueTask<Transition> ResumeAsync(ResumeContext<TState, TTrigger> context);

    protected static Transition Complete(TResult result, string outcome = "Done") => new(TransitionKind.Complete, Values.From(result), outcome);
    protected static Transition Suspend(TState state, params Trigger[] triggers) => new(TransitionKind.Suspend, State: Values.From(state), Triggers: triggers);
    protected static Transition Fault(string code, string message) => new(TransitionKind.Fault, Fault: new ActivityFault(code, message));

    ValueTask<Transition> IStateful.StartAsync(ActivityContext context, bool delivery, JsonNode? trigger) =>
        ExecuteAsync(new StartContext<TTrigger>(context, delivery, trigger));

    ValueTask<Transition> IStateful.ResumeAsync(ActivityContext context, JsonNode? state, JsonNode? trigger) =>
        ResumeAsync(new ResumeContext<TState, TTrigger>(context, Values.To<TState>(state)!, Values.To<TTrigger>(trigger)!));
}

// ---- values --------------------------------------------------------------------------------------------------------

public static class Values
{
    public static JsonNode? From<T>(T value) => value switch
    {
        null => null,
        Unit => null,
        JsonNode node => node.DeepClone(),
        _ => JsonSerializer.SerializeToNode(value),
    };

    public static T? To<T>(JsonNode? node) => node switch
    {
        null => default,
        T same => same,
        _ => node.Deserialize<T>(),
    };

    public static object? To(JsonNode? node, Type type) => node is null ? null : type.IsInstanceOfType(node) ? node : node.Deserialize(type);

    public static JsonNode? Path(JsonNode? node, string? path) => TryPath(node, path, out var value) ? value : null;

    internal static bool TryPath(JsonNode? node, string? path, out JsonNode? value)
    {
        value = node;
        if (string.IsNullOrEmpty(path)) return true;
        foreach (var part in path.Split('.'))
        {
            if (value is JsonObject parent && parent.TryGetPropertyValue(part, out value)) continue;
            value = null;
            return false;
        }
        return true;
    }

    public static bool Truthy(JsonNode? node) => node switch
    {
        null => false,
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        JsonValue v when TryNumber(v, out var d) => d != 0,
        JsonValue v when v.TryGetValue<string>(out var s) => s.Length > 0,
        _ => true,
    };

    /// <summary>A message payload as a value: JSON when it parses, else the text itself (a kernel payload is any string).</summary>
    public static JsonNode? Parse(string? payload)
    {
        if (payload is null) return null;
        try { return JsonNode.Parse(payload); }
        catch (JsonException) { return JsonValue.Create(payload); }
    }

    /// <summary>A JSON number whatever backs it: a parsed element, or a CLR long, int or double.</summary>
    public static bool TryNumber(JsonValue v, out double d)
    {
        if (v.TryGetValue(out d)) return true;
        if (v.TryGetValue<long>(out var l)) { d = l; return true; }
        if (v.TryGetValue<int>(out var i)) { d = i; return true; }
        if (v.TryGetValue<decimal>(out var m)) { d = (double)m; return true; }
        return false;
    }
}

/// <summary>Sets the bound inputs on a fresh activity object. Property lookups are cached per type.</summary>
