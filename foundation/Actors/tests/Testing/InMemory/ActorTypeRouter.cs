using Elsa.Actors.Storage;
using Elsa.Actors.Durable;
using Elsa.Actors.Partitions;

namespace Elsa.Actors.Testing.InMemory;

/// <summary>Lets a check run several actor types in one worker: dispatch by the stored model key, or by the start when
/// the turn creates the row. Any other model goes to the fallback type.</summary>
internal sealed class ActorTypeRouter(IActorType fallback, IReadOnlyDictionary<string, IActorType> types) : IActorType
{
    private IActorType For(string? model) => model is not null && types.TryGetValue(model, out var type) ? type : fallback;

    public bool SupportsFoundationOperator(InstanceRow? row) => For(row?.Model).SupportsFoundationOperator(row);
    bool IActorType.AcceptsFoundationOperator(InstanceRow? row, Message message) => For(row?.Model).AcceptsFoundationOperator(row, message);
    bool IActorType.SupportsFoundationInlineStart(string type) => For(type).SupportsFoundationInlineStart(type);
    bool IActorType.AcceptsQualifiedInlineStart(StartSpec spec, object material, object? issuer) =>
        For(spec.Model).AcceptsQualifiedInlineStart(spec, material, issuer);
    bool IActorType.SupportsTrialWithdrawal => fallback.SupportsTrialWithdrawal || types.Values.Any(type => type.SupportsTrialWithdrawal);
    bool IActorType.AuthorizesTrialWithdrawal(InstanceRow? row, Message message, Message? creator) =>
        For(row?.Model ?? creator?.Start?.Model).AuthorizesTrialWithdrawal(row, message, creator);
    public bool SingleMessage(Message message) => fallback.SingleMessage(message);
    public bool SingleMessage(string? model, InstanceRow? row, Delivery delivery) => For(model).SingleMessage(model, row, delivery);
    public bool SelectsAlone(string? model, InstanceRow? row, Delivery delivery) => For(model).SelectsAlone(model, row, delivery);
    public bool TakesTogether(string? model, Message message) => For(model).TakesTogether(model, message);
    public bool RevisitsHeld(string? model, InstanceRow row, Delivery delivery) => For(model).RevisitsHeld(model, row, delivery);
    public bool Withholds(InstanceRow row, ITurnServices services) => For(row.Model).Withholds(row, services);
    ParkPageCursor? IActorType.FirstUnheldRecoveryInput(InstanceRow row, ParkRelease release, Predicate<InboxKey> isHeld) =>
        For(row.Model).FirstUnheldRecoveryInput(row, release, isHeld);
    bool IActorType.OwnsParkCatchUp(InstanceRow row, Message ticket) => For(row.Model).OwnsParkCatchUp(row, ticket);

    bool IActorType.SettlesWhileWithheld(InstanceRow row, Delivery delivery) => For(row.Model).SettlesWhileWithheld(row, delivery);
    public TurnOutcome? Command(TurnInput input) => For(input.Row?.Model ?? input.Spec?.Model).Command(input);
    public ValueTask<TurnOutcome> TurnAsync(TurnInput input) => For(input.Model).TurnAsync(input);
    public TurnOutcome Park(InstanceRow? row, string actor, IReadOnlyList<Delivery> taken, StartSpec? spec, string error) =>
        For(row?.Model ?? spec?.Model).Park(row, actor, taken, spec, error);
    public TurnOutcome Park(InstanceRow? row, string actor, IReadOnlyList<Delivery> taken, StartSpec? spec, string error, object? pending) =>
        For(row?.Model ?? spec?.Model).Park(row, actor, taken, spec, error, pending);
    public TurnOutcome Write(InstanceRow row, object? state, object? pending) => For(row.Model).Write(row, state, pending);
    public ValueTask<object?> ExecuteJobAsync(string model, IJob job, CancellationToken cancellationToken) =>
        For(model).ExecuteJobAsync(model, job, cancellationToken);
}
