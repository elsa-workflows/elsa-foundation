namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>A workflow that an owner serves: its tenant, its public reference and the row and partition of its actor.</summary>
internal sealed record WorkerRoot(string Tenant, string Reference, string Actor, int Partition, string Fingerprint)
{
    internal bool Owns(InboxKey key) => key.Match is null && key.Scope switch
    {
        0 => key.Id == "root:" + Actor,
        -1 => SelfRows.Actor(key) == Actor || JobRows.DeadlineActor(key) == Actor,
        InboxKey.OccurrenceScope => key.Id.StartsWith(Reference + "/", StringComparison.Ordinal) ||
            key.Id.StartsWith(OperatorEnvelope.OccurrencePrefix + Reference + "/", StringComparison.Ordinal),
        > 0 => JobRows.Actor(key) == Actor,
        _ => false
    };

    /// <summary>Refuses a workflow whose birth names another partition than the one its id belongs to.</summary>
    internal void RequireHome()
    {
        if (new InstanceRef(Actor).Partition != Partition) throw new RootShapeRefusal();
    }
}
