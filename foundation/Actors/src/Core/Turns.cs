namespace Elsa.Actors.Core;

/// <summary>A background attempt. The deadline uses the foundation clock.</summary>
public interface IJob
{
    ActorRef Actor { get; }

    /// <summary>The tenant from protected actor dispatch, when supplied by the Foundation.</summary>
    string? Tenant => null;

    string Key { get; }
    string? Arguments { get; }
    string AttemptId { get; }
    int AttemptNumber { get; }

    /// <summary>How many earlier attempts ended in a <see cref="RetryableJobFailure"/>. Attempts lost with their host don't count.</summary>
    int FailedAttempts { get; }

    /// <summary>How many earlier attempts started and ended without a result, because their host was lost or gave the job back.</summary>
    int LostAttempts => AttemptNumber - 1 - FailedAttempts;
    long? Deadline { get; }
}

/// <summary>
/// What <see cref="IActorType.ExecuteJobAsync"/> returns when the job failed and may run again. The foundation runs it again after
/// <paramref name="RetryAfter"/>, as a new attempt with the same arguments and deadline. The failure ends the job when the deadline comes first.
/// </summary>
/// <param name="RetryAfter">The least time until the next attempt.</param>
/// <param name="Result">The job's result when it does not run again, unless there is an <paramref name="Error"/>.</param>
/// <param name="Error">The job's error when it does not run again.</param>
public sealed record RetryableJobFailure(TimeSpan RetryAfter, object? Result = null, Exception? Error = null);

/// <summary>The durable actor's code. The foundation owns admission, delivery, persistence and recovery.</summary>
public interface IActorType
{
    string Type { get; }
    bool Withholds(ActorHeader header);
    ValueTask TurnAsync(IActorTurn turn, CancellationToken cancellationToken);
    ValueTask<object?> ExecuteJobAsync(IJob job, CancellationToken cancellationToken);
    RestorePlan RestoreWaits(ActorHeader header, string state);

    /// <summary>An upper bound on final-state growth, in bytes of the serialized state.</summary>
    long TerminalGrowth(ActorHeader header, string state);

    bool ProtectsDeletion(ActorHeader header, string state, long now);
}

/// <summary>Implemented by an actor type that requires a contribution sink on each of its turns.</summary>
public interface IActorContributions
{
    /// <summary>The distinct data types the actor may contribute, checked when the actor is registered.</summary>
    IReadOnlyList<Type> ContributionTypes { get; }
}

/// <summary>Stages data in the current actor turn. Available only for actors that declare contributions.</summary>
public interface IActorContributionSink
{
    /// <summary>Supply data of the exact declared type before the actor returns from this invocation.</summary>
    void Add<T>(T data) where T : notnull;
}

/// <summary>A durable lifecycle entry an actor can record while handling the corresponding command.</summary>
public enum ActorLifecycle { Migrated }

/// <summary>The persistence settings accepted by the foundation for a new actor.</summary>
public readonly record struct ActorStartSettings(bool Ephemeral, History History);

/// <summary>The state, inbox, and effects available to one invocation of the actor type.</summary>
public interface IActorTurn
{
    ActorHeader Header { get; }

    /// <summary>The admitted settings on the creator turn.</summary>
    ActorStartSettings? StartSettings { get; }

    /// <summary>The foundation's reading in Unix milliseconds, fixed for the turn.</summary>
    long Now { get; }

    /// <summary>Messages in delivery order. A command is delivered alone.</summary>
    IReadOnlyList<Message> Inbox { get; }
    string? State { get; set; }

    /// <summary>
    /// What this process keeps of the actor beside <see cref="State"/> until its next turn, and never stores. A turn finds what
    /// the last committed turn left. It is null after a restart, on another host, and once this process let the actor go.
    /// </summary>
    object? Memory { get; set; }
    object? Ambient { get; }

    void Emit(string channel, object? item);
    void Reply(Message message, string channel, object? item);
    string Send(ActorRef target, string kind, string? payload = null, long? dueAt = null);
    void Recall(string id);
    ActorRef Start(StartSpec spec, Placement placement = Placement.WithParent, bool detached = false);

    /// <summary>The worker pool that the host has for the jobs of this actor, or null. The actor names it when it starts a job that has no other.</summary>
    string? JobPool { get; }
    /// <param name="pool">The worker pool that runs the job, spelled exactly as its hosts do, or null for the default pool.</param>
    void StartJob(string key, string? arguments = null, TimeSpan? timeout = null, string? pool = null);
    void CancelJob(string key);
    void Hold(Message message);
    void Subscribe(string key, string wait, bool keep = false);
    void Unsubscribe(string key, string wait);
    string Publish(string key, string? payload, TimeSpan keepFor);
    /// <summary>Records activity detail at Full history and an ActorLifecycle entry at every history level.</summary>
    void Record(object entry);
    void End(ActorStatus status, object? output = null);
    /// <summary>Ends the actor with bounded metadata carried only on its parent's terminal notice.</summary>
    void EndWithChildNotice(ActorStatus status, object? output, string noticeMetadata) => End(status, output);
    void SetHeader(string typeData, IReadOnlyDictionary<string, string> labels);
}
