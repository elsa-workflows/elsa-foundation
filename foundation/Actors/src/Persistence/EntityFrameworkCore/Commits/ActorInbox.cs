using Contract = Elsa.Actors.Core;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>Delivers to an existing actor using the same store and transaction as other admissions.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed class ActorInbox(Func<ActorDb> create, TimeSpan window, RootAdmissionPressure? pressure, OwnerWake? wake)
{
    private readonly Targets _targets = new(create, wake);

    public Task<Contract.Admission?> SendAsync(DirectMessage message, CancellationToken token, RootAdmissionPressure.Attempt? reserved = null) =>
        new MessageAdmission(_targets, window, pressure).AdmitAsync(message, token, reserved);

    public Task<Contract.Admission?> OperateAsync(OperatorCommandRequest command, CancellationToken token, RootAdmissionPressure.Attempt? reserved = null) =>
        new OperatorAdmission(_targets, window, pressure).AdmitAsync(command, token, reserved);

    private sealed class Targets(Func<ActorDb> create, OwnerWake? wake) : IDeliveryStore<TargetTransaction>
    {
        public Task<T> RunAsync<T>(Func<TargetTransaction, CancellationToken, Task<T>> work, CancellationToken token,
            bool readOnly = false, CancellationToken? caller = null) =>
            StoreTransaction.RunAsync(create, (store, ct) => work(new TargetTransaction(store), ct), token, readOnly, caller,
                db => wake?.Send(db.InboxWrites));
    }
}
