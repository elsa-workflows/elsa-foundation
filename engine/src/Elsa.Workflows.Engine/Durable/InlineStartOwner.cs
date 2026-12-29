using Elsa.Actors.Addressing;

namespace Elsa.Workflows.Engine.Durable;

/// <summary>Places qualified starts on one worker. The worker binds the creation proof under its turn lock.</summary>
internal sealed class InlineStartOwner(Worker worker)
{
    private readonly Worker _worker = worker;

    internal bool Owns => _worker.Owns;
    internal int Resident => _worker.Resident;
    internal bool SameWorkerAs(InlineStartOwner other) => ReferenceEquals(_worker, other._worker);

    internal (Message Creator, Task<InlineRootResult> Receipt)? TryPlaceQualifiedInlineStart(string name, StartSpec start,
        object material, object? issuer, RootAdmissionPressure? pressure, Func<InstanceRef, Message> bind, HeldRootRequest? held) =>
        _worker.TryPlaceQualifiedInlineStart(name, start, material, issuer, pressure, bind, held);
}
