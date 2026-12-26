namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// The work that needs one transaction over several partitions. A turn of one workflow stays in its own partition; this work does not,
/// because it must hold a name (<see cref="EngineDialect.LockKeysAsync"/>) that is not a row of one partition. A store that spreads
/// its partitions over several databases cannot keep such a transaction, so this list is what it has to solve another way, and it
/// stays short: a new member is a design decision (docs/architecture/storage-model.md, "Transactions across partitions").
/// </summary>
internal enum CrossPartitionWork
{
    /// <summary>A start claims the key that allows one running workflow at a time.</summary>
    ExclusiveStart,

    /// <summary>An event is published, delivered to the workflows that wait for it, or cleaned up.</summary>
    EventPublication,

    /// <summary>A turn starts or stops waiting for an event, or publishes one, in its owner's commit.</summary>
    EventWait,

    /// <summary>A published workflow changes the event keys that start it.</summary>
    EventStartRegistration,

    /// <summary>A schedule is created, changed or removed.</summary>
    ScheduleControl,

    /// <summary>Two first changes of a tenant's retention policy wait for each other.</summary>
    RetentionPolicy,
}

/// <summary>Names the <see cref="CrossPartitionWork"/> of a method that holds key locks. An architecture test refuses a key lock without it.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class CrossesPartitionsAttribute(CrossPartitionWork work) : Attribute
{
    public CrossPartitionWork Work => work;
}
