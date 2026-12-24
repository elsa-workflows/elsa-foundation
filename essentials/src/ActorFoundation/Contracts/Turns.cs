namespace Kernel.Foundation.Contracts;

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
    long? Deadline { get; }
}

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
    void StartJob(string key, string? arguments = null, TimeSpan? timeout = null);
    void CancelJob(string key);
    void Hold(Message message);
    void Subscribe(string key, string wait, bool keep = false);
    void Unsubscribe(string key, string wait);
    string Publish(string key, string? payload, TimeSpan keepFor);
    /// <summary>Records activity detail at Full history and an ActorLifecycle entry at every history level.</summary>
    void Record(object entry);
    /// <summary>Submits independently erasable assignment evidence with this checkpoint.</summary>
    void CaptureAssignment(ActorAssignmentCapture assignment) { }
    void End(ActorStatus status, object? output = null);
    /// <summary>Ends the actor with bounded metadata carried only on its parent's terminal notice.</summary>
    void EndWithChildNotice(ActorStatus status, object? output, string noticeMetadata) => End(status, output);
    /// <summary>
    /// Replaces the output that the actor's own record keeps after <see cref="End"/>, for an output with values that must not
    /// be stored there. The parent's terminal notice and the caller still get the whole output, and the record its names.
    /// </summary>
    void RecordOutput(object output);
    void SetHeader(string typeData, IReadOnlyDictionary<string, string> labels);
}
