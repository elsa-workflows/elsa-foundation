using Elsa.Primitives.Exceptions;
using Elsa.Workflows.Engine.Actors;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// The rows that starts, messages, operator commands and schedules read and write. It runs their work in one transaction, and again when
/// another transaction got in the way. After the commit it tells the owners of the inboxes that got a message.
/// </summary>
internal sealed partial class AdmissionStore(Func<EngineDb> create, OwnerWake? wake = null)
    : IRootStartStore, IProtectedStartStore, IMessageStore, IOperatorStore, IRootScheduleStore
{
    /// <inheritdoc cref="StoreTransaction.RunAsync"/>
    /// <param name="caller">
    /// Bounds the commit, when that is not up to <paramref name="token"/>. A commit that was sent can succeed after its caller stopped waiting.
    /// </param>
    internal Task<T> RunAsync<T>(Func<StoreTransaction, CancellationToken, Task<T>> work, CancellationToken token, bool readOnly = false,
        CancellationToken? caller = null) =>
        StoreTransaction.RunAsync(create, work, token, readOnly, caller, db => wake?.Send(db.InboxWrites));

    Task<T> IRootStartStore.RunAsync<T>(Func<IRootStartTransaction, CancellationToken, Task<T>> work, bool readOnly, CancellationToken token) =>
        RunAsync((store, ct) => work(new StartTransaction(store), ct), token, readOnly);

    Task<T> IProtectedStartStore.ReadAsync<T>(Func<IProtectedStartTransaction, CancellationToken, Task<T>> work, CancellationToken token) =>
        RunAsync((store, ct) => work(new StartTransaction(store), ct), token, readOnly: true);

    Task<T> IProtectedStartStore.WriteAsync<T>(Func<IProtectedStartTransaction, CancellationToken, Task<T>> work, CancellationToken token,
        CancellationToken caller) => RunAsync((store, ct) => work(new StartTransaction(store), ct), token, caller: caller);

    async Task<T> IProtectedStartStore.ProveAsync<T>(Func<IProtectedStartTransaction, CancellationToken, Task<T>> work, bool writing,
        CancellationToken token)
    {
        try { return await RunAsync((store, ct) => work(new StartTransaction(store), ct), token, readOnly: !writing); }
        catch (Exception error) when (!token.IsCancellationRequested && DatabaseFailures.IsTemporary(error))
        {
            throw new TimeoutException("The store could not prove a prepared start.", error);
        }
    }

    Task<T> IMessageStore.RunAsync<T>(Func<IMessageTransaction, CancellationToken, Task<T>> work, bool readOnly, CancellationToken token) =>
        RunAsync((store, ct) => work(new MessageTransaction(store), ct), token, readOnly);

    Task<T> IOperatorStore.RunAsync<T>(Func<IOperatorTransaction, CancellationToken, Task<T>> work, bool readOnly, CancellationToken token) =>
        RunAsync((store, ct) => work(new OperatorTransaction(store), ct), token, readOnly);

    Task<T> IRootScheduleStore.ReadAsync<T>(Func<IRootScheduleTransaction, CancellationToken, Task<T>> work, CancellationToken token) =>
        RunAsync((store, ct) => work(new ScheduleTransaction(store), ct), token, readOnly: true);

    Task<T> IRootScheduleStore.WriteAsync<T>(Func<IRootScheduleTransaction, CancellationToken, Task<T>> work, CancellationToken token) =>
        RunAsync((store, ct) => work(new ScheduleTransaction(store), ct), token);
}
