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

/// <summary>The result of an activity that produces no value.</summary>
public readonly record struct ActivityUnit
{
    public static ActivityUnit Value { get; } = new();
}

/// <summary>A named fault and its author-facing message.</summary>
public sealed record ActivityFault
{
    /// <summary>Metadata key carrying <see cref="Category"/> onto the normalized durable fault record.</summary>
    public const string CategoryMetadataKey = "fault.category";

    /// <summary>Metadata key carrying <see cref="FaultType"/> onto the normalized durable fault record.</summary>
    public const string FaultTypeMetadataKey = "fault.type";

    public ActivityFault(string code, string message, bool isRetryable = false, string? category = null, string? faultType = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        Code = code;
        Message = message;
        IsRetryable = isRetryable;
        Category = Normalize(category);
        FaultType = Normalize(faultType);
    }

    public string Code { get; }
    public string Message { get; }

    /// <summary>
    /// Whether running the same activity again with the same input is safe and may succeed. A <see cref="BackgroundAttribute"/>
    /// activity that allows more than one attempt then runs again before the workflow sees the fault.
    /// </summary>
    public bool IsRetryable { get; }

    /// <summary>
    /// Whether the activity faults on purpose, so that it would fault again however often it runs. A workflow that waits for
    /// a retry when an activity faults doesn't wait for this one.
    /// </summary>
    public bool IsFinal { get; init; }

    /// <summary>
    /// Optional author-chosen classification of the fault (Elsa 3's <c>Fault.Category</c>). Carried onto the
    /// durable fault record's metadata under <see cref="CategoryMetadataKey"/>; null when unclassified.
    /// </summary>
    public string? Category { get; }

    /// <summary>
    /// Optional author-chosen fault type (Elsa 3's <c>Fault.FaultType</c>), orthogonal to <see cref="Code"/>:
    /// the code identifies the failure, the type names the family it belongs to. Carried onto the durable
    /// fault record's metadata under <see cref="FaultTypeMetadataKey"/>; null when unclassified.
    /// </summary>
    public string? FaultType { get; }

    /// <summary>
    /// The classification pair projected as durable-record metadata. Empty when neither is set, so an
    /// unclassified fault persists exactly the shape it did before classification existed.
    /// </summary>
    public IReadOnlyDictionary<string, string> ClassificationMetadata
    {
        get
        {
            var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
            if (Category is not null)
                metadata[CategoryMetadataKey] = Category;
            if (FaultType is not null)
                metadata[FaultTypeMetadataKey] = FaultType;
            return metadata;
        }
    }

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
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
    /// <summary>
    /// The ordered outcomes of a completion. Null uses <see cref="Outcome"/> or the default outcome.
    /// An empty list selects no outcomes.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Outcomes { get; init; }

    /// <summary>Appends effects in the order the activity returned them.</summary>
    public ActivityTransition With(params Effect[] effects) => this with { Effects = [.. Effects ?? [], .. effects] };
}

/// <summary>The value of a declared workflow-reference input, the child inputs, and optional correlation ID.</summary>
public sealed record RunRequest(string Workflow, JsonElement? Input = null, string? CorrelationId = null);

/// <summary>The child run's recorded terminal result.</summary>
public sealed record RunEnded(string RunId, string Status, JsonElement? Output)
{
    /// <summary>Committed fault diagnostics, when the child recorded a terminal receipt.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RunTerminalReceipt? Terminal { get; init; }
}

/// <summary>Safe incident identities from the exact child's committed terminal result.</summary>
public sealed class RunTerminalReceipt(int incidentCount, IReadOnlyList<string> incidentIds, bool incidentsTruncated)
{
    public int IncidentCount { get; } = incidentCount;
    public IReadOnlyList<string> IncidentIds { get; } = incidentIds;
    public bool IncidentsTruncated { get; } = incidentsTruncated;
}

/// <summary>A durable reason to suspend an activity.</summary>
[JsonDerivedType(typeof(Wait.Event), "event")]
[JsonDerivedType(typeof(Wait.Delay), "delay")]
[JsonDerivedType(typeof(Wait.Deadline), "deadline")]
[JsonDerivedType(typeof(Wait.Run), "run")]
[JsonDerivedType(typeof(Wait.Job), "job")]
public abstract record Wait
{
    private Wait() { }

    public sealed record Event(string Key, string? MatchStamp) : Wait
    {
        /// <summary>A passive match cutoff. Expiry neither wakes nor cancels the activity.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DateTimeOffset? MatchDeadline { get; init; }
    }
    public sealed record Delay(TimeSpan Duration) : Wait;
    public sealed record Deadline(DateTimeOffset Instant) : Wait;
    public sealed record Run(RunRequest Request) : Wait;
    public sealed record Job(string Name, JsonElement? Arguments, TimeSpan? Timeout) : Wait
    {
        /// <summary>Exposes the job as an opening wait and carries its handle into the next tracked event wait on the same activity.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool OpensTrackedWait { get; init; }
    }

    public static Wait On(string key, string? matchStamp = null) => new Event(key, matchStamp);
    public static Wait On(string key, string? matchStamp, DateTimeOffset? matchDeadline) =>
        new Event(key, matchStamp) { MatchDeadline = matchDeadline };
    public static Wait For(TimeSpan delay) => new Delay(delay);
    public static Wait Until(DateTimeOffset instant) => new Deadline(instant);
    public static Wait ForRun(RunRequest request) => new Run(request);
    /// <summary>Starts a background job and waits for its result, which <see cref="JobType{TArguments,TResult}.ReadResult"/> reads.</summary>
    /// <param name="timeout">
    /// How long each attempt may run, five minutes by default. The activity faults when it passes. The job waits for a host for any time,
    /// so add <see cref="For"/> or <see cref="Until"/> as a second wait to limit how long the activity waits. That does not stop the job.
    /// </param>
    /// <param name="opensTrackedWait">See <see cref="Job.OpensTrackedWait"/>.</param>
    public static Wait ForJob<TArguments, TResult>(JobType<TArguments, TResult> type, TArguments arguments, TimeSpan? timeout = null,
        bool opensTrackedWait = false) =>
        new Job(type.Name, ActivityValues.ToJson(arguments), timeout) { OpensTrackedWait = opensTrackedWait };
}

/// <summary>A request for the engine to act beyond the immediate activity result.</summary>
[JsonDerivedType(typeof(Effect.Publication), "publish")]
[JsonDerivedType(typeof(Effect.DetachedRun), "start-run")]
[JsonDerivedType(typeof(Effect.Response), "reply")]
[JsonDerivedType(typeof(Effect.Job), "job")]
[JsonDerivedType(typeof(Effect.BodyExit), "exit")]
public abstract record Effect
{
    private Effect() { }

    public sealed record Publication(string Key, JsonElement? Payload) : Effect
    {
        /// <summary>Delivers to matching waits in this instance after commit without publishing a global event.</summary>
        [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool LocalOnly { get; internal init; }

        /// <summary>Also starts the workflows that listen on another key. It resumes none of the waits on that key.</summary>
        [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public CorrelatedStart? Starts { get; internal init; }

        /// <summary>Starts the workflows that listen on <paramref name="Key"/>. Each new run gets the correlation id.</summary>
        public sealed record CorrelatedStart(string Key, string CorrelationId);
    }

    public sealed record DetachedRun(RunRequest Request) : Effect
    {
        /// <summary>An optional top-level result member filled with the committed child run ID.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? RunIdResultMember { get; init; }
    }
    public sealed record Response(JsonElement? Item) : Effect;
    public sealed record Job(string Name, JsonElement? Arguments, TimeSpan? Timeout) : Effect;
    public sealed record BodyExit(string Outcome) : Effect
    {
        /// <summary>The original computed selection, used by the boundary when resolving names and reporting faults.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public JsonElement? ComputedSelection { get; init; }
    }

    public static Effect Publish(string key, JsonElement? payload) => new Publication(key, payload);
    public static Effect StartRun(RunRequest request) => new DetachedRun(request);
    public static Effect StartRun(RunRequest request, string? runIdResultMember) =>
        new DetachedRun(request) { RunIdResultMember = runIdResultMember };
    public static Effect Reply(JsonElement? item) => new Response(item);
    /// <summary>Starts a background job that nothing waits for. It goes on when the workflow ends.</summary>
    /// <param name="timeout">How long each attempt may run, five minutes by default. The time in the queue does not count.</param>
    public static Effect StartJob<TArguments, TResult>(JobType<TArguments, TResult> type, TArguments arguments, TimeSpan? timeout = null) =>
        new Job(type.Name, ActivityValues.ToJson(arguments), timeout);
    public static Effect Exit(string outcome) => new BodyExit(outcome);
}
