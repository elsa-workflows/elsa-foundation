using System.Collections.Concurrent;
using Elsa.AI.Core.Turns;
using Elsa.AI.Sessions;

namespace Elsa.AI.Turns;

/// <summary>
/// The default paused-turn store. Bound to the default session owner, it keeps the paused turn on the owner's session
/// record, so saving the pause also records the Pause claim. Without an owner it is a process-local map.
/// </summary>
internal sealed class InMemoryAssistantTurnStateStore(InMemoryAssistantSessionService? owner = null) : IAssistantTurnStateStore
{
    private readonly ConcurrentDictionary<string, AssistantPausedTurn> _states = new(StringComparer.Ordinal);

    /// <summary>The owner whose session records hold the paused turns, or null for the process-local map.</summary>
    internal InMemoryAssistantSessionService? Owner => owner;

    public Task SaveAsync(AssistantPausedTurn state, CancellationToken cancellationToken = default)
    {
        if (owner is not null) return owner.SavePausedTurnAsync(state, cancellationToken);
        _states[state.SessionId] = state;
        return Task.CompletedTask;
    }

    public Task<AssistantPausedTurn?> FindAsync(string sessionId, CancellationToken cancellationToken = default)
        => owner is not null ? owner.FindPausedTurnAsync(sessionId, cancellationToken) : Task.FromResult(_states.GetValueOrDefault(sessionId));

    public Task RemoveAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        if (owner is not null) return owner.RemovePausedTurnAsync(sessionId, cancellationToken);
        _states.TryRemove(sessionId, out _);
        return Task.CompletedTask;
    }
}
