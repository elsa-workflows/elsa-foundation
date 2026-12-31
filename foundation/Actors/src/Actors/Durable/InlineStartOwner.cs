using Elsa.Actors.Addressing;
using Elsa.Actors.Partitions;

namespace Elsa.Actors.Durable;

/// <summary>Places qualified starts on one worker. The worker binds the creation proof under its turn lock.</summary>
internal sealed class InlineStartOwner(Worker worker)
{
    private readonly Worker _worker = worker;

    internal bool Owns => _worker.Owns;

    /// <summary>The partition group that the worker serves, in which it places every start. 0 is the ordinary partitions.</summary>
    internal int Group { get; } = PartitionGroups.ServedBy(worker.Node);

    internal int Resident => _worker.Resident;
    internal bool SameWorkerAs(InlineStartOwner other) => ReferenceEquals(_worker, other._worker);

    internal (Message Creator, Task<InlineRootResult> Receipt)? TryPlaceQualifiedInlineStart(string name, StartSpec start,
        object material, object? issuer, RootAdmissionPressure? pressure, Func<InstanceRef, Message> bind, HeldRootRequest? held) =>
        _worker.TryPlaceQualifiedInlineStart(Group, name, start, material, issuer, pressure, bind, held);
}
