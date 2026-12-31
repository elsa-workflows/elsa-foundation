using Elsa.Actors.Storage;
using Elsa.Actors.Durable;
using Elsa.Actors.Partitions;

namespace Elsa.Actors.Testing.InMemory;

/// <summary>
/// An actor type that says a terminate of one actor, <paramref name="authorized"/>, may withdraw job trials, and no
/// other. A worker of this type on a store that can clear a job trial (the in-memory store) tries no job while such a
/// terminate is due (<c>Worker.NextTrial</c>), which is how a check makes an owner pass an older job over and try a
/// younger message of the same actor. No owner on a database withdraws job trials, so a check gives this type only to
/// the owner that passes the job over, not to the owner it asserts on. Everything else is the inner type's.
/// </summary>
internal sealed class TrialWithdrawalAuthority(IActorType inner, string authorized) : IActorType
{
    bool IActorType.SupportsTrialWithdrawal => true;
    bool IActorType.AuthorizesTrialWithdrawal(InstanceRow? row, Message message, Message? creator) => message.Target.Id == authorized;

    public bool SupportsFoundationOperator(InstanceRow? row) => inner.SupportsFoundationOperator(row);
    bool IActorType.AcceptsFoundationOperator(InstanceRow? row, Message message) => inner.AcceptsFoundationOperator(row, message);
    bool IActorType.SupportsFoundationInlineStart(string type) => inner.SupportsFoundationInlineStart(type);
    bool IActorType.AcceptsQualifiedInlineStart(StartSpec spec, object material, object? issuer) =>
        inner.AcceptsQualifiedInlineStart(spec, material, issuer);
    public bool SingleMessage(Message message) => inner.SingleMessage(message);
    public bool SingleMessage(string? model, InstanceRow? row, Delivery delivery) => inner.SingleMessage(model, row, delivery);
    public bool SelectsAlone(string? model, InstanceRow? row, Delivery delivery) => inner.SelectsAlone(model, row, delivery);
    public bool TakesTogether(string? model, Message message) => inner.TakesTogether(model, message);
    public bool RevisitsHeld(string? model, InstanceRow row, Delivery delivery) => inner.RevisitsHeld(model, row, delivery);
    public bool Withholds(InstanceRow row, ITurnServices services) => inner.Withholds(row, services);
    ParkPageCursor? IActorType.FirstUnheldRecoveryInput(InstanceRow row, ParkRelease release, Predicate<InboxKey> isHeld) =>
        inner.FirstUnheldRecoveryInput(row, release, isHeld);
    bool IActorType.OwnsParkCatchUp(InstanceRow row, Message ticket) => inner.OwnsParkCatchUp(row, ticket);
    bool IActorType.SettlesWhileWithheld(InstanceRow row, Delivery delivery) => inner.SettlesWhileWithheld(row, delivery);
    public TurnOutcome? Command(TurnInput input) => inner.Command(input);
    public ValueTask<TurnOutcome> TurnAsync(TurnInput input) => inner.TurnAsync(input);
    public TurnOutcome Park(InstanceRow? row, string actor, IReadOnlyList<Delivery> taken, StartSpec? spec, string error) =>
        inner.Park(row, actor, taken, spec, error);
    public TurnOutcome Park(InstanceRow? row, string actor, IReadOnlyList<Delivery> taken, StartSpec? spec, string error, object? pending) =>
        inner.Park(row, actor, taken, spec, error, pending);
    public TurnOutcome Write(InstanceRow row, object? state, object? pending) => inner.Write(row, state, pending);
    public ValueTask<object?> ExecuteJobAsync(string model, IJob job, CancellationToken cancellationToken) =>
        inner.ExecuteJobAsync(model, job, cancellationToken);
}
