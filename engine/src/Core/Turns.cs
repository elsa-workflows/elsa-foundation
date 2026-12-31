using Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Core;

/// <summary>A workflow model's view of a foundation turn, with model-owned in-memory state.</summary>
public interface ITurn
{
    InstanceInfo Instance { get; }

    /// <summary>The foundation's clock in Unix milliseconds, fixed for the turn.</summary>
    long Now { get; }
    IReadOnlyList<Message> Inbox { get; }
    object State { get; set; }

    /// <summary>
    /// What this process keeps of the instance beside <see cref="State"/> until its next turn, and never stores. It is null after a
    /// restart, on another host, and after an operator's command such as suspend or migrate.
    /// </summary>
    object? Memory { get; set; }
    object? Ambient { get; }

    void Emit(string channel, object? item);
    void Reply(Message message, string channel, object? item);
    string Send(ActorRef target, string kind, object? payload = null, long? dueAt = null);
    void Recall(string id);
    ActorRef Start(WorkflowStart spec, Placement placement = Placement.WithParent, bool detached = false);

    /// <summary>The worker pool that the host has for the jobs of this instance, or null. The model names it when it starts a job that has no other.</summary>
    string? JobPool { get; }
    /// <param name="pool">The worker pool that runs the job, spelled exactly as its hosts do, or null for the default pool.</param>
    void StartJob(string key, object? arguments = null, TimeSpan? timeout = null, string? pool = null);
    void CancelJob(string key);
    void Hold(Message message);
    void Subscribe(string key, string wait, bool keep = false);
    void Unsubscribe(string key, string wait);
    string Publish(string key, string? payload, TimeSpan keepFor);
    void Record(object entry);
    /// <summary>Records a value that commits with this turn and expires apart from the journal.</summary>
    void RecordValue(ActorValueRecord value);
    /// <summary>Moves the instance to another workflow (a migration); its definition stays.</summary>
    void Rebind(string workflow);

    /// <summary>
    /// Sets one of the instance's own labels, or removes it with null: metadata reads filter on labels (ActorQuery.Labels),
    /// such as a correlation id or a display name. The host holds them within its budget and refuses one past it, one of
    /// its own names, or a name or value longer than the foundation allows (ArgumentException).
    /// </summary>
    void SetLabel(string name, string? value);

    /// <summary>Atomically sets this workflow's correlation ID and instance name. A null removes the corresponding label.</summary>
    /// <returns>False when the turn cannot write the pair atomically. Neither label changes in that case.</returns>
    /// <exception cref="ArgumentException">The pair violates a label limit. Neither label changes.</exception>
    bool TrySetCorrelationAndInstanceName(string? correlationId, string? instanceName) => false;

    /// <summary>Reads this workflow instance's effective name from the current actor turn.</summary>
    /// <returns>True when the turn supplies that view, including when the name is absent or was cleared.</returns>
    bool TryReadInstanceName(out string? value)
    {
        value = null;
        return false;
    }

    void SetStatus(ActorStatus status, string? subStatus = null, object? output = null);
    /// <summary>Supplies opaque metadata for this workflow's committed child terminal notice.</summary>
    void SetChildNoticeMetadata(string metadata) { }
    /// <summary>Replaces the output that this workflow's own record keeps, without the values that must not be stored there.</summary>
    void RecordOutput(object output);
}
