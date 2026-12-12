using System.Text.Json.Nodes;

namespace Kernel.Native;

// ---- primitives ------------------------------------------------------------------------------------------------------

[EffectFree]
public sealed class WriteLine : Activity
{
    /// <summary>The fallback writer for standalone and prototype models without configured console output.</summary>
    public static TextWriter? Out { get; set; }

    [Input] public string? Text { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(ActivityContext context)
    {
        (context.ConsoleOutput ?? Out)?.WriteLine(Text);
        return new(Complete());
    }
}

/// <summary>
/// The old core's WriteLines: each line on its own, in order, where <see cref="WriteLine"/> writes. Null or empty writes
/// nothing. A line is a string, or a number or Boolean written as its JSON text, and null is an empty line, as the old
/// core's list writes it; anything else faults.
/// </summary>
public sealed class WriteLines : Activity
{
    [Input] public JsonNode? Lines { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(ActivityContext context)
    {
        if (Lines is null) return new(Complete());
        if (Lines is not JsonArray lines || lines.Any(line => line is not (null or JsonValue)))
            return new(Fault("writelines.lines.invalid", "WriteLines takes a list of strings, numbers or Booleans."));
        var text = lines.Select(line => line is null ? "" : line.GetValueKind() == System.Text.Json.JsonValueKind.String ? line.GetValue<string>() : line.ToJsonString()).ToList();
        var output = context.ConsoleOutput ?? WriteLine.Out;
        foreach (var line in text) output?.WriteLine(line);
        return new(Complete());
    }
}

/// <summary>
/// Ends the nearest enclosing loop (For, ForEach, While, Do): it completes with the Break outcome, and Sequence, If,
/// Switch and Flowchart pass that outcome up to the loop, as on the old core. Outside a loop it ends what passes it up.
/// </summary>
public sealed class Break : Activity
{
    public const string Outcome = "Break";

    protected override ValueTask<Transition> ExecuteAsync(ActivityContext context) => new(Complete(Outcome));
}

/// <summary>
/// The old core's Fault: a deliberate fault with the authored code and message, blank ones taking the defaults, and the
/// optional category and fault type recorded with it as authored.
/// </summary>
public sealed class Fault : Activity
{
    public const string DefaultCode = "workflow.fault";
    public const string DefaultMessage = "The workflow faulted.";

    [Input] public string? Code { get; set; }
    [Input] public string? Message { get; set; }
    [Input] public string? Category { get; set; }
    [Input] public string? FaultType { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(ActivityContext context) =>
        new(new Transition(TransitionKind.Fault, Fault: new ActivityFault(Coalesce(Code, DefaultCode), Coalesce(Message, DefaultMessage))
        {
            Category = Category,
            FaultType = FaultType,
        }));

    private static string Coalesce(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
}

/// <summary>
/// The old core's graph Complete: ends the nearest enclosing GraphActivity with the boundary outcomes it names, from any
/// depth in its body. It is unrelated to Break. It names them in one of three ways, exclusively:
/// <list type="bullet">
/// <item><see cref="Outcome"/>: one reference key the boundary declares;</item>
/// <item><see cref="Outcomes"/>: several literal reference keys, which the boundary all passes on (spec 1208 FR-032);</item>
/// <item><see cref="ComputedOutcome"/>, when <see cref="Computed"/>: an expression's value (spec 1248): null for done, an outcome's
/// reference key or name, or a non-empty list of them. Any other value faults this node
/// (<see cref="ComputedOutcomeInvalidFaultCode"/>); a name the boundary does not declare faults the boundary.</item>
/// </list>
/// </summary>
public sealed class Complete : Activity
{
    public const string OutcomeRequiredFaultCode = "activity.graph.complete.outcome-required";
    public const string OutcomeConflictFaultCode = "activity.graph.complete.outcome-conflict";
    public const string ComputedOutcomeInvalidFaultCode = "activity.graph.complete.computed-outcome-invalid";

    /// <summary>The natural outcome's reference key, which a null computed outcome completes with.</summary>
    public const string DoneReferenceKey = "done";

    [Input] public string? Outcome { get; set; }

    /// <summary>Several reference keys, a list of strings.</summary>
    [Input] public JsonNode? Outcomes { get; set; }

    /// <summary>The computed outcome's value; read only when <see cref="Computed"/>.</summary>
    [Input] public JsonNode? ComputedOutcome { get; set; }

    /// <summary>Whether <see cref="ComputedOutcome"/> is bound: the host sets it where it maps a bound computed outcome.</summary>
    [Input] public bool Computed { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(ActivityContext context)
    {
        if (Outcomes is not (null or JsonArray))
            return new(Fault(OutcomeRequiredFaultCode, $"Complete node '{context.NodeId}' reads {Outcomes.ToJsonString()} for 'outcomes', which is not a list of boundary outcomes."));
        var listed = Outcomes as JsonArray;
        var hasListed = listed is { Count: > 0 };
        if (Computed)
        {
            if (!string.IsNullOrWhiteSpace(Outcome) || hasListed)
                return new(Fault(OutcomeConflictFaultCode, $"Complete node '{context.NodeId}' sets both 'computedOutcome' and a literal outcome."));
            var names = ComputedOutcome switch
            {
                null => [DoneReferenceKey],
                JsonValue value when value.GetValueKind() == System.Text.Json.JsonValueKind.String && value.GetValue<string>() is { Length: > 0 } name => [name],
                JsonArray { Count: > 0 } list when list.All(item => item is JsonValue entry && entry.GetValueKind() == System.Text.Json.JsonValueKind.String && entry.GetValue<string>().Length > 0) =>
                    list.Select(item => item!.GetValue<string>()).Distinct(StringComparer.Ordinal).ToArray(),
                _ => (string[]?)null
            };
            if (names is null)
                return new(Fault(ComputedOutcomeInvalidFaultCode,
                    $"Complete node '{context.NodeId}' computed {ComputedOutcome!.ToJsonString()}, which is not an outcome: it must be an outcome name, a non-empty list of outcome names, or null for done."));
            return new(Complete().With(new ExitEffect(names, new ComputedExit(ComputedOutcome?.ToJsonString() ?? "null", $"'{context.NodeId}'"))));
        }
        if (!string.IsNullOrWhiteSpace(Outcome) && hasListed)
            return new(Fault(OutcomeConflictFaultCode, $"Complete node '{context.NodeId}' sets both 'outcome' and 'outcomes'."));
        if (hasListed)
        {
            if (listed!.Any(item => item is not JsonValue entry || entry.GetValueKind() != System.Text.Json.JsonValueKind.String || string.IsNullOrWhiteSpace(entry.GetValue<string>())))
                return new(Fault(OutcomeRequiredFaultCode, $"Complete node '{context.NodeId}' lists a blank boundary outcome in 'outcomes'; every entry must name one."));
            return new(Complete().With(new ExitEffect([.. listed.Select(item => item!.GetValue<string>()).Distinct(StringComparer.Ordinal)])));
        }
        return new(string.IsNullOrWhiteSpace(Outcome)
            ? Fault(OutcomeRequiredFaultCode, $"Complete node '{context.NodeId}' has no boundary outcome.")
            : Complete().With(new ExitEffect([Outcome])));
    }
}

/// <summary>The old core's Inline: its result is its <see cref="Expression"/>'s value, evaluated as any input is.</summary>
public sealed class Inline : Activity<JsonNode?>
{
    [Input] public JsonNode? Expression { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(ActivityContext context) => new(Complete(Expression));
}

public sealed record RunJavaScriptResult(JsonNode? Value);

/// <summary>
/// The old core's RunJavaScript: a program that sees its <see cref="Arguments"/> as <c>args</c>, and the workflow state its
/// node may use through <see cref="ActivityContext.StepState"/> (spec 1264), run in the turn by the
/// host's engine (<see cref="INativeScripts"/>). Its returned value is the result and never selects an outcome (spec 1208
/// FR-008). It selects only by returning <c>complete(result, outcomes)</c> (FR-007): every name, each <c>Done</c> or one of
/// <see cref="PossibleOutcomes"/>, is followed, as Elsa 3's <c>setOutcomes</c> fired each; <c>complete(result, [])</c>
/// follows none; and no selection is <c>Done</c> (FR-002), as Elsa 3 completed a script that called no <c>setOutcome</c>.
/// There is no <c>Unmatched</c> outcome (FR-009). A blank script returns null.
/// </summary>
public sealed class RunJavaScript : Activity<RunJavaScriptResult>
{
    /// <summary>The fault of an invalid selection (spec 1208 FR-007a, FR-007b, FR-016), as on the default runtime.</summary>
    public const string InvalidSelectionCode = "VF-ACT-006";

    /// <summary>The program: a string; null or blank returns null.</summary>
    [Input] public JsonNode? Script { get; set; }
    /// <summary>An object, or null for none.</summary>
    [Input] public JsonNode? Arguments { get; set; }
    /// <summary>A list of outcome names, strings or numbers, or null for the single Done.</summary>
    [Input] public JsonNode? PossibleOutcomes { get; set; }
    /// <summary>Whether the result has the designer's shape, <c>{ value }</c> (spec 1257). The mapper sets it for every published node.</summary>
    [Input] public bool DesignerResult { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(ActivityContext context) =>
        NativeScriptInvocation.RunAsync(Script, Arguments, PossibleOutcomes, context.Scripts, context.StepState,
            context.UndefinedAsNull, DesignerResult, context.CancellationToken);
}

/// <summary>Evaluates the pinned script inputs with the engine and state already selected for this activation.</summary>
internal static class NativeScriptInvocation
{
    internal static async ValueTask<Transition> RunAsync(JsonNode? scriptInput, JsonNode? arguments, JsonNode? possibleOutcomes,
        INativeScripts? scripts, INativeStepState? stepState, bool undefinedAsNull, bool designerResult, CancellationToken cancellationToken)
    {
        string? script = null;
        if (scriptInput is not null && !(scriptInput is JsonValue text && text.GetValueKind() == System.Text.Json.JsonValueKind.String && text.TryGetValue(out script)))
            return Fault("javascript.script.invalid", "RunJavaScript's script must be a string.");
        if (possibleOutcomes is not (null or JsonArray) || possibleOutcomes is JsonArray names && names.Any(n => Name(n) is null))
            return Fault("javascript.outcomes.invalid", "RunJavaScript's possible outcomes must be a list of strings or numbers.");
        var evaluation = new NativeScriptResult(null);
        if (!string.IsNullOrWhiteSpace(script))
        {
            // As on the old core, the arguments matter only to a program that runs.
            if (arguments is not (null or JsonObject))
                return Fault("javascript.arguments.invalid", "RunJavaScript's arguments must be an object.");
            if (scripts is null) return Fault("javascript.unavailable", "The host composes no script engine for RunJavaScript.");
            try { evaluation = await scripts.EvaluateAsync(script, (JsonObject?)arguments ?? [], undefinedAsNull, stepState, cancellationToken); }
            // A cancelled turn is abandoned, whatever an engine throws for it (an engine's own cancellation need not be an OperationCanceledException).
            catch (Exception) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (NativeScriptCompletionException invalid) { return Fault(invalid.Code, invalid.Message); }
            catch (Exception error)
            {
                var message = error.GetType().Name + ": " + error.Message;
                return Fault("javascript.failed", message[..Math.Min(message.Length, 2048)]);
            }
        }
        var result = designerResult ? DesignerResults.Script(evaluation) : Values.From(new RunJavaScriptResult(evaluation.Value));
        switch (evaluation.Selection)
        {
            case NativeScriptSelection.Unspecified:
                return DesignerResults.Complete(result);
            case NativeScriptSelection.Empty:
                // An explicitly empty selection completes and follows no connection (spec 1208 FR-007).
                return Transition.Selecting(result, []);
            default:
                // The node's outcome set is Done plus its possible outcomes (spec 1208 FR-012); a name outside it faults
                // (FR-016), and so does Done beside another name, as on the default runtime. Every name selected is
                // followed, as Elsa 3's setOutcomes fired every one.
                foreach (var selected in evaluation.Outcomes)
                    if (!(selected == "Done" || possibleOutcomes is JsonArray declared && declared.Any(o => Name(o) == selected)))
                        return Fault(RunJavaScript.InvalidSelectionCode, $"The script selected outcome '{selected}', which is not Done or one of this node's possible outcomes.");
                if (evaluation.Outcomes.Count > 1 && evaluation.Outcomes.Contains("Done"))
                    return Fault(RunJavaScript.InvalidSelectionCode, $"The script selected Done together with other outcomes ({string.Join(", ", evaluation.Outcomes)}); Done stands alone.");
                return Transition.Selecting(result, evaluation.Outcomes);
        }
    }

    // A possible outcome is named by a string, or by a number's JSON text, as the old core reads it.
    private static string? Name(JsonNode? node) => node is JsonValue v
        ? v.GetValueKind() switch
        {
            System.Text.Json.JsonValueKind.String => v.GetValue<string>(),
            System.Text.Json.JsonValueKind.Number => v.ToJsonString(),
            _ => null,
        }
        : null;

    private static Transition Fault(string code, string message) => new(TransitionKind.Fault, Fault: new ActivityFault(code, message));
}

/// <summary>A variable write is an engine intrinsic: the interpreter applies it, as Elsa 4's Set intrinsic.</summary>
public sealed class SetVariable : ActivityBase, IIntrinsic
{
    [Input] public string Name { get; set; } = "";
    [Input] public JsonNode? Value { get; set; }
}

/// <summary>A side effect that is not safe to replay: a call to a partner that is not idempotent. The host performs it.</summary>
[External]
public sealed class SendNotification : Activity
{
    [Input] public string? Message { get; set; }
    protected override ValueTask<Transition> ExecuteAsync(ActivityContext context) => new(Complete());
}

/// <summary>
/// An outbound email (round 5 C). Not replay-safe, so External; the host sends it. The effect key is the local part of the
/// message's <c>Message-ID</c>, so a mail server or client that deduplicates by it keeps one copy of a repeat. The
/// domain is the prototype's constant; in a product it is the sending host's.
/// </summary>
[External]
public sealed class SendEmail : Activity
{
    public const string MessageIdDomain = "workflows.elsa.invalid";

    [Input] public string To { get; set; } = "";
    [Input] public string Subject { get; set; } = "";
    [Input] public string Body { get; set; } = "";

    public static string MessageId(string effectKey) => $"<{effectKey}@{MessageIdDomain}>";

    protected override ValueTask<Transition> ExecuteAsync(ActivityContext context) =>
        new(Complete().With(new EmailSendEffect(new OutboundEmail(To, Subject, Body, MessageId(context.EffectKey)))));
}

/// <summary>Slow external work. Background: it runs as the kernel's background job, so the instance still takes a cancel or a timer meanwhile.</summary>
[Background]
public sealed class CallService : Activity<string>
{
    [Input] public string Service { get; set; } = "";
    [Input] public long Milliseconds { get; set; }

    protected override async ValueTask<Transition> ExecuteAsync(ActivityContext context)
    {
        if (Milliseconds > 0) await Task.Delay(TimeSpan.FromMilliseconds(Milliseconds), context.CancellationToken);
        return Complete($"answer of {Service}");
    }
}

/// <summary>
/// How a Timer's interval reads, as on the old core: text that starts with <c>P</c> is an ISO 8601 duration (<c>PT5M</c>),
/// anything else a time span (<c>00:05:00</c>, or <c>1</c> for a day); at least <see cref="MinInterval"/>. The schedule actor
/// reads it with the same rule (its <c>RecurringSchedule.TryParseInterval</c>; layer 3 shares no project between the two).
/// </summary>
public static class ScheduleIntervals
{
    /// <summary>The shortest interval: one second.</summary>
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(1);

    public static bool TryParse(string? text, out TimeSpan interval)
    {
        interval = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        if (text.StartsWith('P'))
        {
            try { interval = System.Xml.XmlConvert.ToTimeSpan(text); }
            catch (Exception refused) when (refused is FormatException or OverflowException) { return false; }
        }
        else if (!TimeSpan.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out interval)) return false;
        return interval >= MinInterval;
    }
}

public sealed record TimerResult(string Interval);

/// <summary>
/// The old core's Timer: a recurring start trigger that starts a new run every <see cref="Interval"/>, counted from each
/// occurrence. The host's schedule actor fires it; the run completes it at once with its interval. A definition with one
/// away from where a run begins is refused, as on the old core (NativeSchedules).
/// </summary>
public sealed class Timer : StatefulActivity<TimerResult, Unit, JsonNode?>
{
    [Input] public string Interval { get; set; } = "";
    /// <summary>Whether the result has the designer's shape, <c>{ interval }</c> (spec 1257). The mapper sets it for every published node.</summary>
    [Input] public bool DesignerResult { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(StartContext<JsonNode?> context) => new(Completed());
    protected override ValueTask<Transition> ResumeAsync(ResumeContext<Unit, JsonNode?> context) => new(Completed());

    private Transition Completed() => DesignerResult ? DesignerResults.Complete(DesignerResults.Timer(Interval)) : Complete(new TimerResult(Interval));
}

public sealed record CronResult(string Expression);

/// <summary>
/// The old core's Cron: a recurring start trigger that starts a new run at each occurrence of its <see cref="Expression"/>,
/// in UTC. The host's schedule actor fires it; the run completes it at once with its expression. A definition with one away
/// from where a run begins is refused, as on the old core (NativeSchedules).
/// </summary>
public sealed class Cron : StatefulActivity<CronResult, Unit, JsonNode?>
{
    [Input] public string Expression { get; set; } = "";
    /// <summary>Whether the result has the designer's shape, <c>{ expression }</c> (spec 1257). The mapper sets it for every published node.</summary>
    [Input] public bool DesignerResult { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(StartContext<JsonNode?> context) => new(Completed());
    protected override ValueTask<Transition> ResumeAsync(ResumeContext<Unit, JsonNode?> context) => new(Completed());

    private Transition Completed() => DesignerResult ? DesignerResults.Complete(DesignerResults.Cron(Expression)) : Complete(new CronResult(Expression));
}

public sealed record DelayState(long Milliseconds);

/// <summary>Elsa 4 wrote a durable timer through a scheduler. Here the trigger becomes a message to self with a due time.</summary>
[TimerWait]
public sealed class Delay : StatefulActivity<Unit, DelayState, JsonNode?>
{
    [Input] public long Milliseconds { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(StartContext<JsonNode?> context) =>
        new(Suspend(new DelayState(Milliseconds), new TimerTrigger(Milliseconds)));

    protected override ValueTask<Transition> ResumeAsync(ResumeContext<DelayState, JsonNode?> context) => new(Complete(default));
}

public sealed record EventResult(string EventName, JsonNode? Payload);

public sealed record EventWaitState(string EventName);

public sealed class Event : StatefulActivity<EventResult, EventWaitState, JsonNode?>
{
    [Input] public string EventName { get; set; } = "";
    /// <summary>Whether a published event starts a run where one begins; false, it only waits (NativeStartTriggers).</summary>
    [Input] public bool CanStartWorkflow { get; set; } = true;
    /// <summary>When set, the wait resumes only on a publish with this correlation id, or on one with none. Blank is none.</summary>
    [Input] public string? CorrelationId { get; set; }
    /// <summary>
    /// A date and time: an event that arrives at or after it does not resume the wait. Expiry does not wake or end it.
    /// Read here, so that a value that is not a date and time faults the activity.
    /// </summary>
    [Input] public JsonNode? ExpiresAt { get; set; }

    public const string InvalidDeadlineFaultCode = "event.deadline-invalid";

    protected override ValueTask<Transition> ExecuteAsync(StartContext<JsonNode?> context)
    {
        if (CanStartWorkflow && context.TryGetTrigger(out var payload)) return new(Complete(new EventResult(EventName, payload)));
        if (!EventCorrelation.TryReadDeadline(ExpiresAt, out var deadline))
            return new(Fault(InvalidDeadlineFaultCode, $"The match deadline '{ExpiresAt?.ToJsonString()}' is not a date and time."));
        return new(Suspend(new EventWaitState(EventName), new EventTrigger(EventName)
        {
            CorrelationId = EventCorrelation.Normalize(CorrelationId),
            ExpiresAt = deadline
        }));
    }

    protected override ValueTask<Transition> ResumeAsync(ResumeContext<EventWaitState, JsonNode?> context) =>
        new(Complete(new EventResult(context.State.EventName, context.Trigger)));
}

/// <summary>Elsa 4 staged the publish through a stager. Here it is an effect: the kernel's publish, ticketed in the commit.</summary>
public sealed class PublishEvent : Activity
{
    [Input] public string EventName { get; set; } = "";
    [Input] public JsonNode? Payload { get; set; }
    /// <summary>When set, only waits with this correlation id resume, and no run starts. Blank is none: every wait of the name hears it.</summary>
    [Input] public string? CorrelationId { get; set; }
    /// <summary>When true, only the waits of this instance hear the event, and no run starts.</summary>
    [Input] public bool IsLocalEvent { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(ActivityContext context) => new(Complete().With(new PublishEffect(EventName, Payload)
    {
        CorrelationId = EventCorrelation.Normalize(CorrelationId),
        Local = IsLocalEvent
    }));
}

/// <summary>How an event's correlation id becomes a kernel key (spec 1259).</summary>
internal static class EventCorrelation
{
    /// <summary>The key every Event wait, Event start and uncorrelated publish of <paramref name="name"/> uses.</summary>
    public static string Key(string name) => "event:" + name;

    /// <summary>
    /// The key of a correlated publish and of the waits that hold its correlation id. Name and id are hashed together,
    /// the name prefixed by its length so no two pairs read alike, so the key has one fixed length whatever the name. It
    /// does not start with <c>event:</c>, so Event starts and the standalone event relay never hear it.
    /// </summary>
    public static string Key(string name, string correlationId) =>
        "event-correlation:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(FormattableString.Invariant($"{name.Length}:{name}{correlationId}"))));

    /// <summary>
    /// A deadline in Unix ms, rounded up: the turn clock counts whole ms, so an event at a time before the exact deadline
    /// still matches, as on the old core.
    /// </summary>
    /// <returns>False for a value that is not a date and time; true, with null, for no value.</returns>
    public static bool TryReadDeadline(JsonNode? value, out long? deadline)
    {
        deadline = null;
        if (value is null) return true;
        DateTimeOffset expiresAt;
        try { expiresAt = Values.To<DateTimeOffset>(value); }
        catch (System.Text.Json.JsonException) { return false; }
        var milliseconds = expiresAt.ToUnixTimeMilliseconds();
        deadline = expiresAt.UtcTicks % TimeSpan.TicksPerMillisecond == 0 ? milliseconds : milliseconds + 1;
        return true;
    }

    /// <summary>A trimmed correlation id; null for a null or blank one.</summary>
    public static string? Normalize(string? correlationId) => string.IsNullOrWhiteSpace(correlationId) ? null : correlationId.Trim();
}
