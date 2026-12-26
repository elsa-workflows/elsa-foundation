namespace Elsa.Locking.Core;

/// <summary>Runs work that only one caller in the cluster may do at a time.</summary>
public static class DistributedLockRunner
{
    /// <summary>
    /// Runs <paramref name="action"/> while this caller alone holds the lock <paramref name="name"/>, and returns its result.
    /// </summary>
    /// <remarks>
    /// The token that the action gets is cancelled too when the lock is lost, for example with its database connection. What
    /// the action has already written by then stays, so a caller that is told to try again must be able to.
    /// </remarks>
    /// <exception cref="TimeoutException">
    /// Another caller held the lock for longer than the provider waits, or the lock was lost before the action was done.
    /// </exception>
    public static async Task<T> RunUnderLockAsync<T>(
        this IDistributedLockProvider provider,
        string name,
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken = default)
    {
        var handle = await provider.AcquireLockAsync(name, cancellationToken: cancellationToken);
        try
        {
            var lost = handle.HandleLostToken;
            using var held = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lost);
            try
            {
                return await action(held.Token);
            }
            catch (Exception exception) when (lost.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                // Not only a cancellation: a database driver may report its cancelled command as an error of its own.
                throw new TimeoutException($"Lock '{name}' was lost before the work that needs it was done.", exception);
            }
        }
        finally
        {
            try
            {
                await handle.DisposeAsync();
            }
            catch (Exception)
            {
                // For example because the lock was lost. That must not replace what the action did, and the lock ends at the latest
                // with its connection.
            }
        }
    }
}
