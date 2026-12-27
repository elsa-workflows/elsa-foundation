using Elsa.Primitives.Exceptions;
using Elsa.Workflows.Engine.Actors;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Workflow starts, executable protection and schedule control share the provider's delivery transaction.</summary>
internal sealed partial class AdmissionStore(Func<EngineDb> create, OwnerWake? wake = null)
    : IRootStartStore, IProtectedStartStore, IRootScheduleStore
{
    internal DeliveryStore Delivery { get; } = new(create, wake);

    Task<T> IRootStartStore.RunAsync<T>(Func<IRootStartTransaction, CancellationToken, Task<T>> work, bool readOnly, CancellationToken token) =>
        Delivery.RunAsync((store, ct) => work(new StartTransaction(store), ct), token, readOnly);

    Task<T> IProtectedStartStore.ReadAsync<T>(Func<IProtectedStartTransaction, CancellationToken, Task<T>> work, CancellationToken token) =>
        Delivery.RunAsync((store, ct) => work(new StartTransaction(store), ct), token, readOnly: true);

    Task<T> IProtectedStartStore.WriteAsync<T>(Func<IProtectedStartTransaction, CancellationToken, Task<T>> work, CancellationToken token,
        CancellationToken caller) => Delivery.RunAsync((store, ct) => work(new StartTransaction(store), ct), token, caller: caller);

    async Task<T> IProtectedStartStore.ProveAsync<T>(Func<IProtectedStartTransaction, CancellationToken, Task<T>> work, bool writing,
        CancellationToken token)
    {
        try { return await Delivery.RunAsync((store, ct) => work(new StartTransaction(store), ct), token, readOnly: !writing); }
        catch (Exception error) when (!token.IsCancellationRequested && DatabaseFailures.IsTemporary(error))
        {
            throw new TimeoutException("The store could not prove a prepared start.", error);
        }
    }

    Task<T> IRootScheduleStore.ReadAsync<T>(Func<IRootScheduleTransaction, CancellationToken, Task<T>> work, CancellationToken token) =>
        Delivery.RunAsync((store, ct) => work(new ScheduleTransaction(store), ct), token, readOnly: true);

    Task<T> IRootScheduleStore.WriteAsync<T>(Func<IRootScheduleTransaction, CancellationToken, Task<T>> work, CancellationToken token) =>
        Delivery.RunAsync((store, ct) => work(new ScheduleTransaction(store), ct), token);
}
