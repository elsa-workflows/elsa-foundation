using System.Diagnostics.CodeAnalysis;
using Elsa.Actors.Addressing;

namespace Elsa.Actors.Ownership;

/// <summary>
/// A transport for hints that an actor's partition may have work. Hints can be lost or repeated.
/// The owner still polls the store for committed messages.
/// </summary>
/// <remarks>Experimental in Elsa 4.0. The storage contract may change in a minor release.</remarks>
[Experimental("ELSAEXP001")]
public interface IWakeSignal
{
    /// <summary>Tell the owner to check the partition containing <paramref name="actor"/>.</summary>
    void Send(InstanceRef actor);

    /// <summary>Register a listener for hints received by this signal.</summary>
    void Listen(Action<InstanceRef> woken);

    /// <summary>
    /// Create a signal with its own listeners. Each send calls the current listeners on the sender's thread.
    /// A listener added during a send first receives the next hint.
    /// </summary>
    static IWakeSignal InProcess() => new InProcessWakeSignal();
}

[Experimental("ELSAEXP001")]
internal sealed class InProcessWakeSignal : IWakeSignal
{
    private readonly List<Action<InstanceRef>> _listeners = [];

    public void Send(InstanceRef actor)
    {
        Action<InstanceRef>[] listeners;
        lock (_listeners) listeners = [.. _listeners];
        foreach (var listener in listeners) listener(actor);
    }

    public void Listen(Action<InstanceRef> woken)
    {
        lock (_listeners) _listeners.Add(woken);
    }
}
