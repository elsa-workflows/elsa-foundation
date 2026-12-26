using System.Data.Common;
using Elsa.Workflows.Engine.Actors;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary><see cref="ProtectInlineCommitAsync"/> with the shared transaction opened as this provider's own type.</summary>
internal delegate ValueTask<bool> ProtectInlineWriteAsync(IReadOnlyList<PendingRootStart> starts,
    Func<DbTransaction, CancellationToken, ValueTask<bool>> write, Func<bool> canCommit, CancellationToken token);

/// <summary>Opens the opaque transaction of the storage contract. A relational store can join only a relational transaction.</summary>
internal static class SharedTransactions
{
    internal static DbTransaction Open(SharedStoreTransaction transaction) => transaction.ProviderTransaction as DbTransaction
        ?? throw new InvalidOperationException("The shared transaction does not belong to a relational store.");

    internal static ProtectInlineWriteAsync? Opened(ProtectInlineCommitAsync? protect) => protect is null ? null :
        (starts, write, canCommit, token) => protect(starts, (transaction, ct) => write(Open(transaction), ct), canCommit, token);
}
