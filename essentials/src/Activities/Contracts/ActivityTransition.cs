using System.Text.Json;
using System.Text.Json.Serialization;

namespace Elsa.Activities;

/// <summary>The four ways an activity callback can end.</summary>
public enum ActivityTransitionKind
{
    Complete,
    Suspend,
    Fault,
    Cancel
}

/// <summary>A named fault and its author-facing message.</summary>
public sealed record ActivityFault(string Code, string Message)
{
    public string? Category { get; init; }
    public string? FaultType { get; init; }
}

/// <summary>The transition and effects an activity returns to the engine.</summary>
public sealed record ActivityTransition(
    ActivityTransitionKind Kind,
    JsonElement? Result = null,
    string? Outcome = null,
    ActivityFault? Fault = null,
    JsonElement? State = null,
    IReadOnlyList<Wait>? Waits = null,
    IReadOnlyList<Effect>? Effects = null)
{
    /// <summary>Appends effects in the order the activity returned them.</summary>
    public ActivityTransition With(params Effect[] effects) => this with { Effects = [.. Effects ?? [], .. effects] };
}

/// <summary>A workflow to start through an input pinned as a workflow reference.</summary>
public sealed record RunRequest(string Workflow, JsonElement? Input = null, string? CorrelationId = null, bool CancelWithParent = true);

/// <summary>The child run's recorded terminal result.</summary>
public sealed record RunEnded(string RunId, string Status, JsonElement? Output);

/// <summary>A durable reason to suspend an activity.</summary>
[JsonDerivedType(typeof(Wait.Event), "event")]
[JsonDerivedType(typeof(Wait.Delay), "delay")]
[JsonDerivedType(typeof(Wait.Deadline), "deadline")]
[JsonDerivedType(typeof(Wait.Run), "run")]
[JsonDerivedType(typeof(Wait.Work), "work")]
public abstract record Wait
{
    private Wait() { }

    public sealed record Event(string Key, string? MatchStamp) : Wait;
    public sealed record Delay(TimeSpan Duration) : Wait;
    public sealed record Deadline(DateTimeOffset Instant) : Wait;
    public sealed record Run(RunRequest Request) : Wait;
    public sealed record Work(string Name, JsonElement? Arguments, TimeSpan? Timeout) : Wait;

    public static Wait On(string key, string? matchStamp = null) => new Event(key, matchStamp);
    public static Wait For(TimeSpan delay) => new Delay(delay);
    public static Wait Until(DateTimeOffset instant) => new Deadline(instant);
    public static Wait ForRun(RunRequest request) => new Run(request);
    public static Wait ForWork(string name, JsonElement? arguments, TimeSpan? timeout = null) => new Work(name, arguments, timeout);
}

/// <summary>A request for the engine to act beyond the immediate activity result.</summary>
[JsonDerivedType(typeof(Effect.Publication), "publish")]
[JsonDerivedType(typeof(Effect.DetachedRun), "start-run")]
[JsonDerivedType(typeof(Effect.Response), "reply")]
[JsonDerivedType(typeof(Effect.BackgroundWork), "work")]
[JsonDerivedType(typeof(Effect.BodyExit), "exit")]
public abstract record Effect
{
    private Effect() { }

    public sealed record Publication(string Key, JsonElement? Payload) : Effect;
    public sealed record DetachedRun(RunRequest Request) : Effect;
    public sealed record Response(JsonElement? Item) : Effect;
    public sealed record BackgroundWork(string Name, JsonElement? Arguments) : Effect;
    public sealed record BodyExit(string Outcome) : Effect;

    public static Effect Publish(string key, JsonElement? payload) => new Publication(key, payload);
    public static Effect StartRun(RunRequest request) => new DetachedRun(request);
    public static Effect Reply(JsonElement? item) => new Response(item);
    public static Effect Work(string name, JsonElement? arguments) => new BackgroundWork(name, arguments);
    public static Effect Exit(string outcome) => new BodyExit(outcome);
}
