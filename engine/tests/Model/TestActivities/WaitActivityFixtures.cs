using System.Text.Json.Serialization;
using System.Text.Json.Nodes;

namespace Elsa.Workflows.Engine.Model;

internal sealed record DelayState(long Milliseconds);

/// <summary>Elsa 4 wrote a durable timer through a scheduler. Here the trigger becomes a message to self with a due time.</summary>
internal sealed class Delay : StatefulActivity<Unit, DelayState, JsonNode?>
{
    [Input] public long Milliseconds { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(StartContext<JsonNode?> context) =>
        new(Suspend(new DelayState(Milliseconds), new TimerTrigger(Milliseconds)));

    protected override ValueTask<Transition> ResumeAsync(ResumeContext<DelayState, JsonNode?> context) => new(Complete(default));
}

internal sealed record EventResult(string EventName, JsonNode? Payload);

internal sealed record EventWaitState(string EventName);

internal sealed class Event : StatefulActivity<EventResult, EventWaitState, JsonNode?>
{
    [Input] public string EventName { get; set; } = "";
    /// <summary>Whether a published event starts a run where one begins; false, it only waits (StartOption).</summary>
    [Input] public bool CanStartWorkflow { get; set; } = true;

    protected override ValueTask<Transition> ExecuteAsync(StartContext<JsonNode?> context)
    {
        if (CanStartWorkflow && context.TryGetTrigger(out var payload)) return new(Complete(new EventResult(EventName, payload)));
        return new(Suspend(new EventWaitState(EventName), TestWf.EventWait(EventName)));
    }

    protected override ValueTask<Transition> ResumeAsync(ResumeContext<EventWaitState, JsonNode?> context) =>
        new(Complete(new EventResult(context.State.EventName, context.Trigger)));
}

/// <summary>Elsa 4 staged the publish through a stager. Here it is an effect: the engine's publish, ticketed in the commit.</summary>
internal sealed class PublishEvent : Activity
{
    [Input] public string EventName { get; set; } = "";
    [Input] public JsonNode? Payload { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(TestContext context)
    {
        return new(Complete().With(new PublishKeyEffect(EventKey.Of(EventName), Payload)));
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
internal sealed record DispatchResult(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonNode? Output,
    string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ChildWorkflowExecutionId = null)
{
    internal const string Dispatched = "Dispatched";
    internal const string Completed = "Completed";
}

internal sealed record DispatchState(string Workflow);

internal sealed record ChildDone([property: JsonPropertyName("status")] string Status, [property: JsonPropertyName("output")] JsonNode? Output,
    [property: JsonPropertyName("runId")] string Child);

/// <summary>Starts <see cref="Count"/> detached children in one turn.</summary>
internal sealed class DispatchBatch : Activity
{
    [Input] public string Workflow { get; set; } = "";
    [Input] public int Count { get; set; }
    [Input] public string Mode { get; set; } = Modes.Balanced;

    protected override ValueTask<Transition> ExecuteAsync(TestContext context) =>
        new(Complete().With(Enumerable.Range(0, Count)
            .Select(_ => (Effect)new DispatchEffect(Workflow, null, Mode) { ReferenceInput = nameof(Workflow) }).ToArray()));
}

/// <summary>
/// Elsa 4 read the parent's state, executable and node pin from stores and staged a dispatch record. Here: without a
/// wait, a detached start effect; with a wait, a child trigger (the engine's Start) and its child-finished message.
/// </summary>
internal sealed class DispatchWorkflow : StatefulActivity<DispatchResult, DispatchState, ChildDone>
{
    internal override IReadOnlyList<string> PreserveAbsentCaptures => [nameof(DispatchResult.Output)];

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
        return new(Complete(new DispatchResult(output, status, context.Trigger.Child), status));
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
