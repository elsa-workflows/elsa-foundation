namespace Elsa.PacedCalls.Core;

/// <summary>
/// Keeps the calls and their gates for all hosts. Every method is one atomic step. Starting, settling and cleaning up
/// happen one after the other for the same endpoint, whichever host asks. Times come from one shared clock, not from the hosts.
/// </summary>
public interface IPacedCallStore
{
    /// <summary>Adds a call that is due at once. Returns <c>false</c> when a call with this id was added before.</summary>
    Task<bool> AddAsync(string id, PacedEndpoint endpoint, string request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts the call that is due first, or returns <c>null</c> when none is due or the gate lets none through. The caller
    /// sends it at once: its time runs from this step. Skips the calls that <see cref="CleanUpAsync"/> ends.
    /// </summary>
    Task<PacedCall?> StartNextAsync(PacedEndpoint endpoint, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records what a started call brought back. Returns <c>false</c>, and changes nothing, when the result came too late to count.
    /// </summary>
    Task<bool> SettleAsync(PacedCall started, CallResult result, PacedEndpoint endpoint, CancellationToken cancellationToken = default);

    /// <summary>
    /// Frees the places of calls whose host stopped halfway, and ends waiting calls that may not be sent anymore: they
    /// waited longer than <see cref="PacedEndpoint.MaxAge"/>, or may have arrived at an endpoint that doesn't recognize repeats. Returns how many calls changed.
    /// </summary>
    Task<int> CleanUpAsync(PacedEndpoint endpoint, CancellationToken cancellationToken = default);

    Task<PacedCall?> FindAsync(string id, CancellationToken cancellationToken = default);
}
