namespace Elsa.Actors.Admissions;

/// <summary>
/// Runs an admission against the part of the transaction it needs. A store with a wider transaction
/// can serve the same admission without opening another transaction.
/// </summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public interface IDeliveryStore<out TTransaction>
{
    /// <summary>
    /// Runs <paramref name="work"/> in one transaction and commits it. An exception rolls the transaction back. A store may run the work again
    /// after it lost a lock or a race, so the work must not keep anything from an earlier run. A store that can reach the owners of the workflows
    /// wakes those that got a message after the commit. Without that they find it at their next poll.
    /// </summary>
    /// <param name="work">The work, which gets <paramref name="token"/>.</param>
    /// <param name="token">Bounds the work. Once it is cancelled, no commit begins.</param>
    /// <param name="readOnly">Whether the work writes nothing. The store then does not wait for the right to write.</param>
    /// <param name="caller">
    /// Bounds the commit, when that is not up to <paramref name="token"/>. So a commit that landed is not reported as refused.
    /// </param>
    Task<T> RunAsync<T>(Func<TTransaction, CancellationToken, Task<T>> work, CancellationToken token, bool readOnly = false,
        CancellationToken? caller = null);
}
