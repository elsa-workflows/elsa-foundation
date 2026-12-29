using System.Text.Json;

namespace Elsa.Activities;

public sealed record PublishOptions(string EventId, TimeSpan? KeepFor = null);

public sealed record RequestOptions(
    string EventId, DateTimeOffset Deadline, bool ReplyBeforeCommit = false, string? ServedStart = null)
{
    /// <summary>Acknowledge admission of an exact served start without holding for its reply.</summary>
    public bool StartWithoutReply { get; init; }

    /// <summary>Deliver to the matching wait cohort and hold for its first reply.</summary>
    public bool AllowMultipleWaiters { get; init; }
}

public enum EventReplyStatus
{
    Replied,
    Ended,
    NoReceiver,
    TimedOut,
    HostLost,
    Refused,
    Accepted
}

public enum EventRunStatus
{
    Finished,
    Faulted,
    Cancelled
}

public enum EventRefusal
{
    RateLimited,
    Busy,
    InboxFull,

    /// <summary>The workflow's activation strategy allows no second run beside the one in <see cref="EventReply.RunId"/>.</summary>
    AlreadyRunning
}

public sealed record EventReply(
    EventReplyStatus Status, JsonElement? Item = null, string? RunId = null, EventRunStatus? RunStatus = null,
    EventRefusal? Refusal = null, TimeSpan? RetryAfter = null);

public interface IWorkflowEvents
{
    ValueTask PublishAsync(string key, JsonElement? payload, PublishOptions options, CancellationToken cancellationToken = default);
    ValueTask<EventReply> RequestAsync(string key, JsonElement? payload, RequestOptions options, CancellationToken cancellationToken = default);
}

public enum WaitState
{
    Live,
    Resumed,
    Gone,
    /// <summary>The committed work that opens a tracked event wait has yet to settle.</summary>
    Opening,
    /// <summary>The committed wait belongs to a parked workflow and cannot yet accept a delivery.</summary>
    Parked
}

public sealed record WaitStatus(WaitState State, string? EventId = null);

public interface IWorkflowWaits
{
    ValueTask<WaitStatus> FindAsync(string runId, string waitId, CancellationToken cancellationToken = default);
    ValueTask AcknowledgeAsync(string runId, string waitId, string eventId, CancellationToken cancellationToken = default);
}

public abstract record Recurrence
{
    private Recurrence() { }

    public sealed record Interval(TimeSpan Duration) : Recurrence;
    public sealed record Cron(string Expression) : Recurrence;
}

/// <summary>Schedules ordinary publications of registered event keys within the current tenant.</summary>
/// <remarks>Each occurrence can resume matching waits and start matching published workflows. The schedule's
/// lifetime is independent of the workflows that consume its events.</remarks>
public interface IRecurringEvents
{
    /// <summary>Creates or updates a schedule at a positive revision. Older revisions have no effect.</summary>
    ValueTask SetAsync(string key, Recurrence recurrence, long revision, CancellationToken cancellationToken = default);

    /// <summary>Disarms a schedule at a positive revision, including when a Set has yet to arrive.</summary>
    ValueTask RemoveAsync(string key, long revision, CancellationToken cancellationToken = default);
}

public enum TriggerReach
{
    Request,
    Recurrence,
    Publish
}

public sealed record TriggerStart(string Key, TriggerReach Reach, Recurrence? Recurrence = null)
{
    /// <summary>
    /// Where a request from outside reaches this start, for <see cref="TriggerReach.Request"/>. Each address has one owner on
    /// a host: publishing claims it, and is refused when a standalone trigger or another published workflow has it.
    /// </summary>
    public IReadOnlyList<TriggerAddress> Addresses { get; init; } = [];
}

/// <summary>One address from outside, such as an HTTP method and route.</summary>
/// <param name="StimulusType">The kind of address, which the standalone triggers of that kind claim too.</param>
/// <param name="StimulusHash">Identifies the address among those of its kind.</param>
/// <param name="Metadata">What the kind needs to find two addresses that take the same requests.</param>
public sealed record TriggerAddress(string StimulusType, string StimulusHash, IReadOnlyDictionary<string, string> Metadata);

public sealed record ServedTrigger(
    string Definition,
    string Workflow,
    string ActivityId,
    string Type,
    IReadOnlyDictionary<string, JsonElement> LiteralInputs,
    IReadOnlySet<string> BoundInputs,
    bool StartsRun,
    TriggerStart? Start = null,
    string? ServedStart = null);

public sealed record TriggerCheck(IReadOnlyDictionary<string, TriggerStart> Starts, IReadOnlyList<ActivityFault> Refusals);

/// <summary>Checks and projects a module's triggers from an ordered snapshot of served publications.</summary>
/// <remarks>Register request route indexes as keyed services under <see cref="TriggerReach.Request"/> as well as
/// ordinary services so the host can validate request routes when it reopens retained publications.
/// Register recurrence indexes under <see cref="TriggerReach.Recurrence"/> to project managed scheduled starts.</remarks>
public interface ITriggerIndex
{
    string KeyPrefix { get; }
    IReadOnlySet<string> ActivityTypes { get; }
    TriggerCheck Check(IReadOnlyList<ServedTrigger> candidates, IReadOnlyList<ServedTrigger> served);

    /// <summary>Why this host cannot take a new publication of these triggers, or null when it can.</summary>
    /// <remarks>
    /// For requirements on the configuration of the host, such as an authorization policy that an endpoint names. A publication
    /// that is already stored is not asked again, so it still opens after the configuration changed. The module must therefore
    /// also refuse such a trigger when it fires.
    /// </remarks>
    ValueTask<ActivityFault?> AdmitAsync(IReadOnlyList<ServedTrigger> candidates, CancellationToken cancellationToken = default) => new((ActivityFault?)null);

    ValueTask ApplyAsync(IReadOnlyList<ServedTrigger> triggers, long generation, CancellationToken cancellationToken = default);
}
