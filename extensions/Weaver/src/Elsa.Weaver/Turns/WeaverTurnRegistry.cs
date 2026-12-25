using Elsa.Weaver.Core.Contributions;
using Elsa.Weaver.Core.Turns;

namespace Elsa.Weaver.Turns;

/// <summary>Process-lifetime foreground leases; a turn can only be cancelled through its owning session.</summary>
internal sealed class WeaverTurnRegistry : IWeaverTurnRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ActiveTurn> _active = new(StringComparer.Ordinal);

    public CancellationToken Register(string sessionId, string turnId)
    {
        lock (_gate)
        {
            if (_active.ContainsKey(sessionId))
                throw new WeaverContributionException("A foreground turn is already active for this session.");
            var source = new CancellationTokenSource();
            _active.Add(sessionId, new(turnId, source));
            return source.Token;
        }
    }

    public bool Cancel(string sessionId, string turnId)
    {
        CancellationTokenSource source;
        lock (_gate)
        {
            if (!_active.TryGetValue(sessionId, out var active) || active.TurnId != turnId)
                return false;
            source = active.Source;
        }
        try { source.Cancel(); return true; }
        catch (ObjectDisposedException) { return false; }
    }

    public void Unregister(string sessionId, string turnId)
    {
        CancellationTokenSource? source = null;
        lock (_gate)
            if (_active.TryGetValue(sessionId, out var active) && active.TurnId == turnId)
            {
                source = active.Source;
                _active.Remove(sessionId);
            }
        source?.Dispose();
    }

    public bool IsActive(string sessionId)
    {
        lock (_gate) return _active.ContainsKey(sessionId);
    }

    /// <summary>
    /// Cancels the session's registered turn, whatever its identity, because this process lost the session's ownership;
    /// false when none is registered. The turn is marked superseded first, so its cancellation is never taken for the
    /// owner's stop.
    /// </summary>
    internal bool CancelSession(string sessionId)
    {
        string turnId;
        lock (_gate)
        {
            if (!_active.TryGetValue(sessionId, out var active)) return false;
            active.Superseded = true;
            turnId = active.TurnId;
        }
        return Cancel(sessionId, turnId);
    }

    /// <summary>Whether the registered turn was cancelled because this process lost the session's ownership.</summary>
    internal bool IsSuperseded(string sessionId, string turnId)
    {
        lock (_gate) return _active.TryGetValue(sessionId, out var active) && active.TurnId == turnId && active.Superseded;
    }

    private sealed class ActiveTurn(string turnId, CancellationTokenSource source)
    {
        public string TurnId { get; } = turnId;
        public CancellationTokenSource Source { get; } = source;
        /// <summary>Set under the registry monitor when ownership loss, not the owner, cancelled the turn.</summary>
        public bool Superseded { get; set; }
    }
}
