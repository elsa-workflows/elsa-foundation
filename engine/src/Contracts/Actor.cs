namespace Elsa.Workflows.Engine.Contracts;

public enum ActorStatus { Running, Finished, Faulted, Cancelled }

public enum History { Full, State, Minimal }

public sealed record ActorHeader(
    ActorRef Ref,
    string Type,
    string Tenant,
    ActorStatus Status,
    string? Fault,
    ActorRef? Parent,
    long? EndedAt,
    string TypeData,
    IReadOnlyDictionary<string, string> Labels);

/// <param name="Labels">The labels the actor's header carries from its birth, within the header's label limit. A root's
/// <c>executable</c> label is also recorded with its birth, so a store can tell whether an executable still has actors.</param>
public sealed record StartSpec(
    string Type,
    string TypeData,
    string? Input = null,
    bool Ephemeral = false,
    History History = History.Full,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, string>? Labels = null)
{
    /// <summary>
    /// When set, a tenant has at most one actor with this key that has not ended. A start is refused with
    /// <see cref="RefusalReason.AlreadyRunning"/> while there is one.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ExclusiveKey { get; init; }
}

/// <summary>A routing hint. The foundation chooses the address.</summary>
public enum Placement { WithParent, Spread }

/// <summary>The inbox entry as seen by the actor. Times and classifications used by delivery stay internal.</summary>
public sealed record Message(string Id, string Kind, string? Payload = null, ActorRef? Sender = null, EventDelivered? Event = null);

public sealed record EventDelivered(string Key, string Id, string Wait);

public sealed record JobFinished(string Key, string? Result, string? Error);

/// <summary>A notice with Final set to false reports a Park and leaves the parent waiting.</summary>
public sealed record ChildFinished(ActorRef Child, ActorStatus Status, string? Output, bool Final)
{
    /// <summary>Optional opaque metadata authored with the exact child's committed end.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? NoticeMetadata { get; init; }
}

public sealed record TimerSpec(string Id, string Kind, string? Payload, long Due);

public sealed record JobSpec(string Key, string? Arguments)
{
    /// <summary>The original absolute deadline on the actor's clock, when the job has a timeout.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? Deadline { get; init; }

    /// <summary>The worker pool that runs the job, or null for the default pool.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Pool { get; init; }
}

public sealed record SubscriptionSpec(string Key, string Wait, bool Keep);

/// <summary>A supplied field is outside the foundation's representable metadata and message budget.</summary>
public sealed class MetadataLimitExceeded(string? parameter, int limitBytes)
    : ArgumentException($"The field must be representable in its text encoding and fit in {limitBytes:N0} bytes. A name must not end with a space.", parameter)
{
    public int LimitBytes { get; } = limitBytes;
}

public sealed record RestorePlan(
    IReadOnlyList<TimerSpec> Timers,
    IReadOnlyList<JobSpec> Jobs,
    IReadOnlyList<SubscriptionSpec> Subscriptions);

public static class Kinds
{
    public const string Start = "start";
    public const string JobFinished = "job-finished";
    public const string Event = "event";
    public const string ChildFinished = "child-finished";
    public const string Suspend = "engine.suspend";
    public const string Resume = "engine.resume";
    public const string Terminate = "engine.terminate";
    public const string Delete = "engine.delete";
    public const string Recover = "engine.recover";
    public const string Discard = "engine.discard";
    public const string Migrate = "engine.migrate";

    public static bool IsCommand(string kind) =>
        kind is Suspend or Resume or Terminate or Delete or Recover or Discard or Migrate;
}
