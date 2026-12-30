using Elsa.Primitives.Exceptions;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Takes deliveries, and wakes the owners of the workflows that got one after the commit.</summary>
internal sealed class DeliveryStore(Func<EngineDb> create, OwnerWake? wake = null) : IDeliveryStore
{
    /// <inheritdoc cref="StoreTransaction.RunAsync"/>
    /// <param name="caller">
    /// Bounds the commit, when that is not up to <paramref name="token"/>. A commit that was sent can succeed after its caller stopped waiting.
    /// </param>
    internal Task<T> RunAsync<T>(Func<StoreTransaction, CancellationToken, Task<T>> work, CancellationToken token, bool readOnly = false,
        CancellationToken? caller = null) =>
        StoreTransaction.RunAsync(create, work, token, readOnly, caller, db => wake?.Send(db.InboxWrites));

    Task<T> IDeliveryStore<IDeliveryTransaction>.RunAsync<T>(Func<IDeliveryTransaction, CancellationToken, Task<T>> work, CancellationToken token, bool readOnly,
        CancellationToken? caller) => RunAsync((store, ct) => work(new DeliveryTransaction(store), ct), token, readOnly, caller);

    public bool IsTemporary(Exception error) => DatabaseFailures.IsTemporary(error);

    /// <summary>Writes inbox rows and any other staged changes in the caller's transaction.</summary>
    internal static async Task SendAsync(EngineDb db, EngineDbContext engine, IReadOnlyList<StoredMessage> messages, CancellationToken token)
    {
        db.InboxWrites.UnionWith(messages.Select(message => message.Partition));
        await EngineDialect.For(db).SaveMessagesAsync(engine, messages, token);
    }
}
