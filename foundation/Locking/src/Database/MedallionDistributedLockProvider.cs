using Medallion.Threading;
using Microsoft.Extensions.Logging;
using IDistributedLockProvider = Elsa.Locking.Core.IDistributedLockProvider;
using IDistributedSynchronizationHandle = Elsa.Locking.Core.IDistributedSynchronizationHandle;

namespace Elsa.Locking.Database;

/// <summary>
/// Adapts one of Medallion's database lock providers to <see cref="IDistributedLockProvider"/>, filling in the feature's
/// acquisition timeout when a caller passes none. The same shape as <c>Elsa.Locking.FileSystem</c>'s adaptor, kept
/// separate rather than shared so neither provider package depends on the other.
/// </summary>
internal sealed class MedallionDistributedLockProvider(
    Medallion.Threading.IDistributedLockProvider inner, TimeSpan defaultTimeout, ILogger<MedallionDistributedLockProvider> logger) : IDistributedLockProvider
{
    public IDistributedSynchronizationHandle? TryAcquireLock(string name, TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
        Wrap(name, inner.TryAcquireLock(name, timeout ?? defaultTimeout, cancellationToken));

    public async ValueTask<IDistributedSynchronizationHandle?> TryAcquireLockAsync(string name, TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
        Wrap(name, await inner.TryAcquireLockAsync(name, timeout ?? defaultTimeout, cancellationToken));

    public async ValueTask<IDistributedSynchronizationHandle> AcquireLockAsync(string name, TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
        new Handle(name, await inner.AcquireLockAsync(name, timeout ?? defaultTimeout, cancellationToken), logger);

    private Handle? Wrap(string name, Medallion.Threading.IDistributedSynchronizationHandle? handle) =>
        handle is null ? null : new Handle(name, handle, logger);

    private sealed class Handle(string name, Medallion.Threading.IDistributedSynchronizationHandle inner, ILogger logger) : IDistributedSynchronizationHandle
    {
        public CancellationToken HandleLostToken => inner.HandleLostToken;

        public void Dispose()
        {
            try { inner.Dispose(); }
            catch (Exception error) { LogFailedRelease(error); }
        }

        public async ValueTask DisposeAsync()
        {
            try { await inner.DisposeAsync(); }
            catch (Exception error) { LogFailedRelease(error); }
        }

        private void LogFailedRelease(Exception error) =>
            logger.LogWarning(error, "Could not release lock '{LockName}'. The database releases it when the connection ends.", name);
    }
}
