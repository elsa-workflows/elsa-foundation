using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Delivers messages and operator commands and wakes the affected owners after commit.</summary>
internal sealed partial class DeliveryStore(Func<EngineDb> create, OwnerWake? wake = null) : IMessageStore, IOperatorStore
{
    /// <inheritdoc cref="StoreTransaction.RunAsync"/>
    /// <param name="caller">
    /// Bounds the commit, when that is not up to <paramref name="token"/>. A commit that was sent can succeed after its caller stopped waiting.
    /// </param>
    internal Task<T> RunAsync<T>(Func<StoreTransaction, CancellationToken, Task<T>> work, CancellationToken token, bool readOnly = false,
        CancellationToken? caller = null) =>
        StoreTransaction.RunAsync(create, work, token, readOnly, caller, db => wake?.Send(db.InboxWrites));

    Task<T> IMessageStore.RunAsync<T>(Func<IMessageTransaction, CancellationToken, Task<T>> work, bool readOnly, CancellationToken token) =>
        RunAsync((store, ct) => work(new MessageTransaction(store), ct), token, readOnly);

    Task<T> IOperatorStore.RunAsync<T>(Func<IOperatorTransaction, CancellationToken, Task<T>> work, bool readOnly, CancellationToken token) =>
        RunAsync((store, ct) => work(new OperatorTransaction(store), ct), token, readOnly);

    /// <summary>Writes inbox rows and any other staged changes in the caller's transaction.</summary>
    internal static async Task SendAsync(EngineDb db, EngineDbContext engine, IReadOnlyList<StoredMessage> messages, CancellationToken token)
    {
        db.InboxWrites.UnionWith(messages.Select(message => message.Partition));
        await EngineDialect.For(db).SaveMessagesAsync(engine, messages, token);
    }
}
