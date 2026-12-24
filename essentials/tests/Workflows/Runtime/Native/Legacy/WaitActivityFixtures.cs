using System.Text.Json.Serialization;
using System.Text.Json.Nodes;

namespace Kernel.Native;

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

public sealed class Event : StatefulActivity<EventResult, EventWaitState, JsonNode?>, IPrototypePublishStart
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
        if (!TryReadDeadline(ExpiresAt, out var deadline))
            return new(Fault(InvalidDeadlineFaultCode, $"The match deadline '{ExpiresAt?.ToJsonString()}' is not a date and time."));
        return new(Suspend(new EventWaitState(EventName), TestWf.EventWait(EventName, Normalize(CorrelationId), deadline)));
    }

    protected override ValueTask<Transition> ResumeAsync(ResumeContext<EventWaitState, JsonNode?> context) =>
        new(Complete(new EventResult(context.State.EventName, context.Trigger)));

    internal static string? Normalize(string? correlationId) => string.IsNullOrWhiteSpace(correlationId) ? null : correlationId.Trim();

    private static bool TryReadDeadline(JsonNode? value, out DateTimeOffset? deadline)
    {
        deadline = null;
        if (value is null) return true;
        try { deadline = Values.To<DateTimeOffset>(value); }
        catch (System.Text.Json.JsonException) { return false; }
        return true;
    }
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

    protected override ValueTask<Transition> ExecuteAsync(ActivityContext context)
    {
        var key = Event.Normalize(CorrelationId) is { } correlation ? EventCorrelation.Key(EventName, correlation) : EventCorrelation.Key(EventName);
        return new(Complete().With(new PublishKeyEffect(key, Payload, IsLocalEvent)));
    }
}

/// <summary>
/// A Dispatch Workflow's result, in the shape the designer's activity declares (spec 1245 FR-001 to FR-004a).
/// </summary>
/// <param name="Output">
/// The child's outputs by name after a child that completed, and an empty object after one that faulted or was
/// cancelled. Absent without a wait: a capture of it then writes nothing.
/// </param>
/// <param name="Status">Dispatched, Completed, Faulted or Cancelled: the outcome's name.</param>
/// <param name="ChildWorkflowExecutionId">The run the Dispatch Workflow started.</param>
public sealed record DispatchResult(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonNode? Output,
    string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ChildWorkflowExecutionId = null)
{
    /// <summary>
    /// What a faulted child ended with (its fault's code and message). The designer's activity has no such output, so
    /// no published workflow reads it; a workflow authored for the Native model can.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonNode? Fault { get; init; }

    internal const string Dispatched = "Dispatched";
    internal const string Completed = "Completed";
}

public sealed record DispatchState(string Workflow);

public sealed record ChildDone(string Status, JsonNode? Output, string Child);

/// <summary>
/// Elsa 4 read the parent's state, executable and node pin from stores and staged a dispatch record. Here: without a
/// wait, a detached start effect; with a wait, a child trigger (the kernel's Start) and its child-finished message.
/// </summary>
public sealed class DispatchWorkflow : StatefulActivity<DispatchResult, DispatchState, ChildDone>, IPrototypeCaptureBehavior
{
    IReadOnlyList<string> IPrototypeCaptureBehavior.PreserveAbsentCaptures => [nameof(DispatchResult.Output)];

    internal const string InvalidInputFaultCode = "dispatch.input.invalid";
    /// <summary>The designer's input that names the child, under which publication pins it.</summary>
    internal const string ReferenceInput = "WorkflowDefinitionId";

    [Input] public string Workflow { get; set; } = "";
    [Input] public JsonObject? Input { get; set; }
    [Input] public bool WaitForCompletion { get; set; }

    /// <summary>The child's correlation id. Unbound or blank, the child gets the parent's, as the designer's activity gives it.</summary>
    [Input] public JsonNode? CorrelationId { get; set; }
    [Input] public string Mode { get; set; } = Modes.Balanced;

    protected override ValueTask<Transition> ExecuteAsync(StartContext<ChildDone> context)
    {
        if (!TryReadCorrelationId(CorrelationId, out var correlationId))
            return new(Fault(InvalidInputFaultCode,
                $"The correlation id is not text of at most {NativeLabels.MaxValueBytes:N0} UTF-8 bytes."));
        return new(WaitForCompletion
            // A waited child is the parent's own: cancelling the parent, or this activity, cancels it. Without a wait
            // the child is detached and nothing cancels it with its parent.
            ? Suspend(new DispatchState(Workflow), new ChildTrigger(Workflow, Input, Mode) { ReferenceInput = ReferenceInput, CorrelationId = correlationId })
            // The model adds the child's id when the effect starts it.
            : Complete(new DispatchResult(null, DispatchResult.Dispatched), DispatchResult.Dispatched).With(new DispatchEffect(Workflow, Input, Mode)
            {
                ReferenceInput = ReferenceInput,
                CorrelationId = correlationId,
                RunIdResultMember = nameof(DispatchResult.ChildWorkflowExecutionId)
            }));
    }

    protected override ValueTask<Transition> ResumeAsync(ResumeContext<DispatchState, ChildDone> context)
    {
        // The outcome names the status. Only a child that completed has outputs to carry; any other end reads as none.
        var status = context.Trigger.Status switch { "Finished" => DispatchResult.Completed, var other => other };
        // A published child's output is an object; a Native-authored child may set any value, which passes as it is.
        var output = status == DispatchResult.Completed && context.Trigger.Output is { } outputs ? outputs : new JsonObject();
        var fault = status == "Faulted" ? context.Trigger.Output : null;
        return new(Complete(new DispatchResult(output, status, context.Trigger.Child) { Fault = fault }, status));
    }

    // Null for an unbound or blank id, which leaves the child with the parent's.
    private static bool TryReadCorrelationId(JsonNode? value, out string? correlationId)
    {
        correlationId = null;
        if (value is null) return true;
        if (value is not JsonValue scalar || scalar.GetValueKind() != System.Text.Json.JsonValueKind.String || !scalar.TryGetValue<string>(out var text))
            return false;
        if (string.IsNullOrWhiteSpace(text)) return true;
        correlationId = text.Trim();
        return System.Text.Encoding.UTF8.GetByteCount(correlationId) <= NativeLabels.MaxValueBytes;
    }
}
