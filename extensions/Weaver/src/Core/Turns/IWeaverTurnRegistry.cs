
namespace Elsa.Weaver.Core.Turns;

/// <summary>
/// Tracks in-flight turns so they can be cancelled out-of-band (e.g. a Stop button posts to the cancel endpoint).
/// </summary>
public interface IWeaverTurnRegistry
{
    /// <summary>Registers a turn and returns a token that is cancelled when <see cref="Cancel"/> is called for it.</summary>
    CancellationToken Register(string sessionId, string turnId);

    /// <summary>Cancels a registered turn. Returns false if the turn id is unknown.</summary>
    bool Cancel(string sessionId, string turnId);

    /// <summary>Removes and disposes a turn's cancellation source.</summary>
    void Unregister(string sessionId, string turnId);

    bool IsActive(string sessionId);
}
