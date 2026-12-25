using Kernel.Durable;

namespace Kernel.Foundation.Hosting;

/// <summary>
/// Starts that a host protects before they are admitted, in one engine store. <see cref="ProtectedRootAdmission"/> and
/// <see cref="PreparedStartProofs"/> hold the rules; a store supplies transactions and rows. An exception rolls a transaction back.
/// A store may run the work again after it lost a lock, so the work must not keep anything from an earlier run.
/// </summary>
internal interface IProtectedStartStore
{
    /// <summary>Runs <paramref name="work"/>, which writes nothing, without waiting for the right to write.</summary>
    Task<T> ReadAsync<T>(Func<IProtectedStartTransaction, CancellationToken, Task<T>> work, CancellationToken token);

    /// <summary>
    /// Runs <paramref name="work"/> in one transaction and commits it. <paramref name="token"/> bounds the work. Once the commit
    /// has begun only <paramref name="caller"/> may end the wait, so that a commit that landed is not reported as refused.
    /// </summary>
    Task<T> WriteAsync<T>(Func<IProtectedStartTransaction, CancellationToken, Task<T>> work, CancellationToken token, CancellationToken caller);

    /// <summary>
    /// Runs <paramref name="work"/> on one snapshot of the store. It throws <see cref="TimeoutException"/> when the store cannot
    /// answer for a reason that passes.
    /// </summary>
    Task<T> ProveAsync<T>(Func<IProtectedStartTransaction, CancellationToken, Task<T>> work, bool writing, CancellationToken token);
}

/// <summary>One open transaction on protected starts. A read sees what others committed before it began, or a store runs the work again.</summary>
internal interface IProtectedStartTransaction
{
    Task<RootIssuer> ReadIssuerAsync(CancellationToken token);

    /// <summary>The store's clock, in Unix milliseconds.</summary>
    Task<long> ReadClockAsync(CancellationToken token);

    /// <summary>The root that the operation started, while its receipt lives, or null.</summary>
    Task<string?> FindStartedAsync(string tenant, string operationDigest, CancellationToken token);

    /// <summary>
    /// The root that the Event target already started, or null when it still waits. Refuses a target that is unknown or asks for
    /// another start. With <paramref name="settling"/> it also keeps others from settling the target until the transaction ends.
    /// </summary>
    Task<string?> FindEventStartedAsync(string tenant, string target, StartSpec start, bool settling, CancellationToken token);

    /// <summary>Records that the prepared root settled the Event target.</summary>
    Task SettleEventAsync(string tenant, string target, StartSpec start, PreparedRootStart prepared, CancellationToken token);

    /// <summary>Records a preparation, so that cleanup keeps the executable it selects.</summary>
    Task RecordPreparationAsync(PreparedRootStart prepared, string? executable, CancellationToken token);

    /// <summary>Removes the exact preparation. False when it no longer exists.</summary>
    Task<bool> TryRemovePreparationAsync(PreparedRootStart prepared, CancellationToken token);

    /// <summary>
    /// Writes the root's birth, its first message and the operation's receipt, which lives for <paramref name="keepFor"/>. When a
    /// live receipt already names another root, it writes nothing and returns that root; otherwise it returns null.
    /// </summary>
    Task<string?> TryCreateRootAsync(string tenant, string operationDigest, RootCreation root, TimeSpan keepFor, CancellationToken token);

    /// <summary>Whether the exact prepared root was born. A birth stays after its workflow retired.</summary>
    Task<bool> IsBornAsync(PreparedRootStart prepared, CancellationToken token);

    /// <summary>Whether the exact prepared root retired, can never start, or neither.</summary>
    Task<RootStartProof> ReadProofAsync(PreparedRootStart prepared, CancellationToken token);

    /// <summary>Whether a root that has not retired, or a preparation, selects the executable.</summary>
    Task<bool> HasLiveExecutableAsync(string tenant, string executable, CancellationToken token);

    /// <summary>The first response the exact root committed under the key, or null.</summary>
    Task<PreparedRootResponse?> ReadResponseAsync(PreparedRootStart prepared, string key, CancellationToken token);

    /// <summary>Removes a bounded number of the tenant's preparations whose deadline is at or before <paramref name="now"/>.</summary>
    Task<int> RemoveExpiredPreparationsAsync(string tenant, long now, CancellationToken token);
}
