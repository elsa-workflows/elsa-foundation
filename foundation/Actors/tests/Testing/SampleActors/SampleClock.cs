using Elsa.Actors.Durable;

namespace Elsa.Actors.SampleActors;

/// <summary>Forwards sample model clock operations to the active turn.</summary>
public sealed class SampleClock
{
    private readonly ICommitClock _clock;
    internal SampleClock(ICommitClock clock) => _clock = clock;

    public bool Available => _clock.Available;
    public void Require() => _clock.Require();
    public string Capture() => _clock.Capture();
    public long? Resolve(string reference) => _clock.Resolve(reference);
    public void Release(string reference) => _clock.Release(reference);
}
