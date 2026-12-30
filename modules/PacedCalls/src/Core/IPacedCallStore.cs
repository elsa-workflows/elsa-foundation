namespace Elsa.PacedCalls.Core;

/// <summary>
/// Keeps the calls and their gates for all hosts. Every method is one atomic step. Everything that changes a gate, and starting,
/// settling, cleaning up and expiring calls, happens one after the other for the same endpoint, whichever host asks. Times come from one shared clock, not from the hosts.
/// </summary>
public interface IPacedCallStore
{
    /// <summary>Adds a call that is due at once. Returns <c>false</c> when a call with this id was added before.</summary>
    Task<bool> AddAsync(NewPacedCall call, PacedEndpoint endpoint, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts the call that is due first, or returns <c>null</c> when none is due or the gate lets none through. The caller
    /// sends it at once: its time runs from this step. Skips the calls that <see cref="CleanUpAsync"/>
    /// and <see cref="ExpireAsync"/> end.
    /// </summary>
    Task<PacedCall?> StartNextAsync(PacedEndpoint endpoint, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records what a started call brought back, and returns the call as it is now. Returns <c>null</c>, and changes nothing,
    /// when the result came too late to count.
    /// </summary>
    Task<PacedCall?> SettleAsync(PacedCall started, CallResult result, PacedEndpoint endpoint, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gives the caller the turn to check whether a closed endpoint is back, or returns <c>null</c> when no check is due. One caller
    /// at a time has the turn, until the returned moment. The caller sends the check at once.
    /// </summary>
    Task<DateTimeOffset?> StartHealthCheckAsync(PacedEndpoint endpoint, CancellationToken cancellationToken = default);

    /// <summary>Records what a health check found, unless the turn went to another caller since.</summary>
    /// <param name="turn">What <see cref="StartHealthCheckAsync"/> returned.</param>
    Task SettleHealthCheckAsync(PacedEndpoint endpoint, DateTimeOffset turn, bool isUp, CancellationToken cancellationToken = default);

    /// <summary>
    /// Frees the places of calls whose host stopped halfway, and ends waiting calls that may have arrived at an
    /// endpoint that can't handle a repeat. Returns how many calls changed, at most a batch at a time.
    /// </summary>
    Task<int> CleanUpAsync(PacedEndpoint endpoint, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ends calls past their <see cref="PacedCall.ExpiresAt"/>, those of every endpoint: a host can still have calls of an endpoint that is no
    /// longer set up. Returns how many calls it changed, at most a batch at a time.
    /// </summary>
    Task<int> ExpireAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes finished calls whose result is due to be offered to their workflow, those of every endpoint. Each comes back
    /// after <see cref="PacedCall.HandBackInterval"/>, until it is removed.
    /// </summary>
    Task<IReadOnlyList<PacedCall>> TakeFinishedAsync(int count, CancellationToken cancellationToken = default);

    /// <summary>Removes a call, unless another host changed it in the meantime.</summary>
    Task RemoveAsync(PacedCall call, CancellationToken cancellationToken = default);

    Task<PacedCall?> FindAsync(string id, CancellationToken cancellationToken = default);
}
