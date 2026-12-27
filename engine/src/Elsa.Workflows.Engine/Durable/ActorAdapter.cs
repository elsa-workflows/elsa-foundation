using System.Text;
using Elsa.Workflows.Engine.Partitions;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Contracts;
using Durable = Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Durable;

/// <summary>Runs a contract actor in the owner's turn. The adapter only stages effects.</summary>
internal sealed partial class ActorAdapter : Elsa.Workflows.Engine.Durable.IActorType
{
    private readonly Elsa.Workflows.Engine.Durable.InMemoryStore? inMemory;
    private readonly ActorCore.IActorType actor;
    private readonly ActorCore.IActorType? auxiliaryActor;
    private readonly (Elsa.Workflows.Engine.Durable.Requests Requests, string Node)? local;
    private readonly IRootDispatchHeaders? roots;
    private readonly Elsa.Workflows.Engine.Durable.FoundationSelfIssuer? issueSelf;
    private readonly Func<string, string>? rootJobHandle;
    private readonly bool rootHeldReplies;
    private readonly int rootTerminalOutputLimit;
    private readonly Func<CancellationToken, ValueTask<long>>? rootTimedJobClock;
    private bool rootTimedJobSettlement => rootTimedJobClock is not null;
    // The job workers of this host: a commit added a job to a partition, or changed the jobs of a run.
    internal Action<int>? WakeQueued;
    internal Action<string>? WakeRunning;
    internal bool HoldsRoots => roots is not null;
    internal bool HostsDifferentActor(string instance, Elsa.Workflows.Engine.Durable.InstanceRow? row) =>
        roots is null && (row is { Retired: false } ? row.Model != actor.Type :
            store.PendingStartForAnotherActor(instance, row?.Creation ?? 0, actor.Type));
    internal bool OwnsQualifiedWorkerResults(Elsa.Workflows.Engine.Durable.FoundationSelfIssuer? issuer) =>
        HoldsRoots && issuer is not null && ReferenceEquals(issueSelf, issuer);
    internal bool AcceptsQualifiedWorkerCallback(ActorCore.ActorHeader header, string? parent) =>
        rootJobHandle is not null && rootTimedJobSettlement && RootActor(header.Type) is { } handler &&
        !handler.Withholds(header with { Parent = RootParent(header.Tenant, parent, 1) });
    private Elsa.Workflows.Engine.Durable.InMemoryStore store => inMemory ?? throw new NotSupportedException("This provider does not implement this foundation operation.");

    internal ActorAdapter(Elsa.Workflows.Engine.Durable.InMemoryStore store, ActorCore.IActorType actor,
        (Elsa.Workflows.Engine.Durable.Requests Requests, string Node)? local = null)
    {
        inMemory = store;
        ValidateContributions(actor);
        store.BindContributions(actor);
        this.actor = actor;
        this.local = local;
    }

    internal ActorAdapter(IRootDispatchHeaders roots, ActorCore.IActorType actor, Elsa.Workflows.Engine.Durable.FoundationSelfIssuer? issueSelf = null,
        Func<string, string>? rootJobHandle = null,
        Func<CancellationToken, ValueTask<long>>? rootTimedJobClock = null, bool rootHeldReplies = false,
        int rootTerminalOutputLimit = 0,
        ActorCore.IActorType? auxiliaryActor = null, (Elsa.Workflows.Engine.Durable.Requests Requests, string Node)? local = null)
    {
        RequireRootActors(actor, auxiliaryActor);
        (this.roots, this.actor, this.issueSelf, this.rootJobHandle, this.rootTimedJobClock, this.rootHeldReplies,
            this.rootTerminalOutputLimit, this.auxiliaryActor, this.local) =
            (roots, actor, issueSelf, rootJobHandle, rootTimedJobClock, rootHeldReplies, rootTerminalOutputLimit, auxiliaryActor, local);
    }

    // The composed provider currently maps recorded values only.
    private static void ValidateContributions(ActorCore.IActorType actor)
    {
        if (actor is ActorCore.IActorContributions declaration &&
            (declaration.ContributionTypes is not [var type] || type != typeof(Contract.ActorValueRecord)))
            throw new NotSupportedException($"Actor '{actor.Type}' must declare exactly one supported recorded value type.");
    }

    internal static void RequireRootActors(ActorCore.IActorType primary, ActorCore.IActorType? auxiliary)
    {
        ArgumentNullException.ThrowIfNull(primary);
        ValidateContributions(primary);
        if (auxiliary is null) return;
        ValidateContributions(auxiliary);
        if (string.IsNullOrWhiteSpace(auxiliary.Type) || !Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.FitsName(auxiliary.Type) ||
            auxiliary.Type == primary.Type)
            throw new ArgumentException("An auxiliary root requires a valid actor type distinct from the primary actor.", nameof(auxiliary));
    }

    private bool IsAuxiliary(string? type) => auxiliaryActor is not null && type == auxiliaryActor.Type;

    private ActorCore.IActorType? RootActor(string? type) =>
        type == actor.Type ? actor : IsAuxiliary(type) ? auxiliaryActor : null;

    internal static Func<ActorCore.ActorHeader, bool> RootWithholding(ActorCore.IActorType primary, ActorCore.IActorType? auxiliary) =>
        auxiliary is null ? primary.Withholds : header =>
            header.Type == primary.Type ? primary.Withholds(header) : header.Type == auxiliary.Type && auxiliary.Withholds(header);

    private const int TerminalEnvelopeLimit = 16_457_728;
    private const int TerminalHeaderReserve = 16_384;
    private const int MaxFaultTextBytes = 4_096;

    public bool SupportsFoundationOperator(Elsa.Workflows.Engine.Durable.InstanceRow? row) => roots is null && row?.Model == actor.Type;
    bool Elsa.Workflows.Engine.Durable.IActorType.AcceptsFoundationOperator(Elsa.Workflows.Engine.Durable.InstanceRow? row, Elsa.Workflows.Engine.Durable.Message message) =>
        roots is null ? SupportsFoundationOperator(row) : row is not null && RootActor(row.Model) is not null &&
            (IsRootControl(message) || IsRootRecover(message) ||
                !IsAuxiliary(row.Model) && roots.SupportsChildren && message.Kind == Elsa.Workflows.Engine.Durable.Kinds.Terminate && MatchesRootChildInput(row, message));
    bool Elsa.Workflows.Engine.Durable.IActorType.SupportsFoundationInlineStart(string type) => roots is null && type == actor.Type;
    bool Elsa.Workflows.Engine.Durable.IActorType.AcceptsQualifiedInlineStart(Elsa.Workflows.Engine.Durable.StartSpec spec, object material, object? issuer) =>
        spec.Model == actor.Type && ReferenceEquals(roots?.InlineIssuer, issuer) &&
        roots?.ValidateInlineMaterial?.Invoke(spec, material) == true;

    bool Elsa.Workflows.Engine.Durable.IActorType.SupportsTrialWithdrawal => roots is null;
    Func<CancellationToken, ValueTask<long>>? Elsa.Workflows.Engine.Durable.IActorType.RootTimedJobPublicationClock => rootTimedJobClock;

    bool Elsa.Workflows.Engine.Durable.IActorType.AuthorizesTrialWithdrawal(Elsa.Workflows.Engine.Durable.InstanceRow? row, Elsa.Workflows.Engine.Durable.Message message, Elsa.Workflows.Engine.Durable.Message? creator)
    {
        if (message.Kind != ActorCore.Kinds.Terminate) return false;
        if (row is null)
            return creator is { BindFoundationChild: true, InboxScope: Elsa.Workflows.Engine.Durable.InboxKey.ChildCreatorScope,
                   Start: { Parent: { } creatorParent, ParentCreation: > 0, Creation.Generation: var creation } start } &&
                start.Model == actor.Type && creator.Target == message.Target && creator.TargetCreation == creation &&
                message.TargetCreation == creation && message.Operator is null && message.InboxKey.HasIssuedOrigin &&
                message.Sender == creatorParent && message.SenderCreation == start.ParentCreation;
        if (!SupportsFoundationOperator(row) || row.ParkDiscard?.Kind == Elsa.Workflows.Engine.Durable.ParkClearKind.Terminate) return false;
        if (store.FoundationTurnHeader(row).Park is not null)
            return (row.ParkRecovery is null || row.Status == Elsa.Workflows.Engine.Durable.InstanceStatus.Running || row.Children is not null || row.Jobs is not null) &&
                store.AuthorizesDrainingTerminate(row, message);
        if (message.Operator is { Selection: { } selection })
        {
            if (row.Status != Elsa.Workflows.Engine.Durable.InstanceStatus.Running && row.Children is null && row.Jobs is null) return false;
            var identity = store.FoundationIdentity(row.Id, row.Creation);
            return store.MatchesFoundationSelection(identity.Tenant, identity.Reference, selection);
        }
        if (message.Operator is not null) return row.Status == Elsa.Workflows.Engine.Durable.InstanceStatus.Running;
        if (row.Status != Elsa.Workflows.Engine.Durable.InstanceStatus.Running && (row.Children is null || message.ActorAuthored)) return false;
        return row.Parent is not null && message.InboxKey.HasIssuedOrigin &&
            message.Sender == row.Parent && message.SenderCreation == row.ParentCreation;
    }

    // A qualified root's Park holds while it is Faulted without a terminal mark. S5b-3b: a protected Delete ends a parked root
    // Faulted under its terminal mark; that root has ended, so it neither withholds nor keeps an input.
    private static bool IsRootParked(Elsa.Workflows.Engine.Durable.InstanceRow row) =>
        row is { Status: Elsa.Workflows.Engine.Durable.InstanceStatus.Faulted, Retired: false } && row.FoundationDispatchHeader?.Terminal is null;

    public bool Withholds(Elsa.Workflows.Engine.Durable.InstanceRow row, Elsa.Workflows.Engine.Durable.ITurnServices services)
    {
        if (roots is not null)
            return IsRootParked(row) ||
                row.Status == Elsa.Workflows.Engine.Durable.InstanceStatus.Running && RootActor(row.Model)?.Withholds(RootHeader(row)) == true;
        // A replacement owner can load a pending job before it sees a turn for this actor.
        if (row.Model != actor.Type || row.ParkDiscard?.Kind == Elsa.Workflows.Engine.Durable.ParkClearKind.Terminate) return true;
        var checkpoint = store.FoundationTurnHeader(row);
        if (row.ParkRecovery is not null)
            return row.Status == Elsa.Workflows.Engine.Durable.InstanceStatus.Running && RecoveryWithholds(Header(checkpoint));
        return checkpoint.Park is not null || !row.ParkDiscarded && actor.Withholds(Header(checkpoint));
    }

    bool Elsa.Workflows.Engine.Durable.IActorType.SettlesWhileWithheld(Elsa.Workflows.Engine.Durable.InstanceRow row, Elsa.Workflows.Engine.Durable.Delivery delivery) =>
        roots is not null ? CanKeepRootParkArrival(row, delivery) || CanSettleParkedTimedJob(row, delivery) || RefusesAuxiliaryInput(row, delivery) ||
            delivery.Durable && IsRootRecover(delivery.Message) :
        row.Model == actor.Type && row.ParkDiscard?.Kind != Elsa.Workflows.Engine.Durable.ParkClearKind.Terminate &&
        (row.ParkRecovery is null && store.FoundationTurnHeader(row).Park is not null
            ? !delivery.Message.IsControl
            : SettlesEndedChildNotice(row, delivery.Message) ||
                delivery.Message.Kind == Elsa.Workflows.Engine.Durable.Kinds.JobDeadline || delivery.IsWorkerJobCompletion && delivery.JobDeadline is not null);

    private static bool SettlesEndedChildNotice(Elsa.Workflows.Engine.Durable.InstanceRow? row, Elsa.Workflows.Engine.Durable.Message message) =>
        message.Kind == ActorCore.Kinds.ChildFinished && row is
            { EndedDuringParkRecovery: true, Status: not Elsa.Workflows.Engine.Durable.InstanceStatus.Running, ParkRecovery: null, ParkDiscarded: false };

    // Keep unauthenticated input separate from the auxiliary actor's self timers and job results.
    private bool RefusesAuxiliaryInput(Elsa.Workflows.Engine.Durable.InstanceRow? row, Elsa.Workflows.Engine.Durable.Delivery delivery) =>
        row is not null && IsAuxiliary(row.Model) &&
        delivery.Message is { InboxScope: Elsa.Workflows.Engine.Durable.InboxKey.FoundationOccurrenceScope, Operator: null, FoundationScheduleControl: null };

    private bool CanKeepRootParkArrival(Elsa.Workflows.Engine.Durable.InstanceRow row, Elsa.Workflows.Engine.Durable.Delivery delivery) =>
        roots is not null && IsRootParked(row) && delivery.Durable &&
        delivery.Message.Target.Id == row.Id && CapturesParkArrival(delivery) && !RefusesAuxiliaryInput(row, delivery) &&
        (delivery.Message is
        { InboxScope: Elsa.Workflows.Engine.Durable.InboxKey.FoundationOccurrenceScope, TargetCreation: 1, EventMatch: null, ActorAuthored: false,
            Sender: null, Operator: null, StorageId: not null, ReplyTo: null } ||
        issueSelf is not null && Elsa.Workflows.Engine.Durable.FoundationSelfSend.IsSelfInput(delivery.Message, row.Id, row.Creation));

    private static bool CapturesParkArrival(Elsa.Workflows.Engine.Durable.Delivery delivery) => !delivery.Message.IsControl && !delivery.IsWorkerJobCompletion;

    public bool SingleMessage(Elsa.Workflows.Engine.Durable.Message message) => message.Kind is ActorCore.Kinds.ChildFinished or Elsa.Workflows.Engine.Durable.Kinds.JobDeadline ||
        rootTimedJobSettlement && message.FoundationJobResult;

    public bool SelectsAlone(string? model, Elsa.Workflows.Engine.Durable.InstanceRow? row, Elsa.Workflows.Engine.Durable.Delivery delivery) =>
        RefusesAuxiliaryInput(row, delivery) || SettlesEndedChildNotice(row, delivery.Message) ||
        roots is not null && row is not null && issueSelf is { } issuer &&
            Elsa.Workflows.Engine.Durable.FoundationInlineRetry.Matches(issuer, row, delivery.Message) ||
        roots?.SupportsChildren == true && delivery.Message.Kind == Elsa.Workflows.Engine.Durable.Kinds.Terminate && MatchesRootChildInput(row, delivery.Message) ||
        roots is not null && delivery.Message.Operator is { QualifiedTerminal: not null } or { RootThenDelete: true } or { RootParkMark: not null } ||
        !delivery.Held && (SingleMessage(delivery.Message) || delivery.Message.ReplyTo is not null ||
            delivery.IsWorkerJobCompletion && (rootJobHandle is not null || delivery.JobDeadline is not null || IsParked(row)));

    private bool IsParked(Elsa.Workflows.Engine.Durable.InstanceRow? row) => roots is null && row is { Status: Elsa.Workflows.Engine.Durable.InstanceStatus.Faulted, ParkRecovery: null } &&
        store.FoundationTurnHeader(row).Park is not null;

    public Elsa.Workflows.Engine.Durable.TurnOutcome? Command(Elsa.Workflows.Engine.Durable.TurnInput input)
    {
        var delivery = input.Taken[input.From];
        var message = delivery.Message;
        if (input.Row is null && input.Spec is { } spec && !HeaderLimits.FitsStart(spec.Model, spec.Definition, spec.Input))
            return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, null, input.Taken, "StartHeaderTooLarge");
        if (RootActor(input.Row?.Model ?? input.Spec?.Model) is null)
            return RefuseRootInput(input, "UnknownActorType");
        if (RefusesAuxiliaryInput(input.Row, delivery))
            return RefuseRootInput(input, "RootDispatchUnavailable");
        // Recover of a running or suspended root is a stale selection. Ended roots settle it through the root refusal.
        if (roots is not null && input.Row is { } recoverTarget &&
            (recoverTarget.Status == Elsa.Workflows.Engine.Durable.InstanceStatus.Running || IsRootParked(recoverTarget)) &&
            input.Taken is [{ Durable: true } recover] && IsRootRecover(recover.Message))
            return RecoverRootPark(input, recoverTarget, recover);
        if (input.Row is { } parkedJobTarget && input.Taken is [var parkedCompletion] && CanSettleParkedTimedJob(parkedJobTarget, parkedCompletion))
            return SettleParkedTimedJob(input, parkedJobTarget, parkedCompletion);
        if ((RefuseOnParkedRoot(input) ?? RefuseStaleParkCommand(input)) is { } parkedRefusal) return parkedRefusal;
        if (roots is not null && input.Row is { } qualifiedPark && input.Taken.All(item => CanKeepRootParkArrival(qualifiedPark, item)))
        {
            if (input.Taken.Any(item => item.Attempts >= input.MaxAttempts))
                return Park(qualifiedPark, input.Actor, input.Taken, input.Spec, "Attempt limit reached.");
            var revision = checked(qualifiedPark.Revision + 1);
            return new(input.Actor)
            {
                Expected = qualifiedPark.Revision, Row = qualifiedPark with { Revision = revision }, Revision = revision, Status = qualifiedPark.Status,
                Consumed = [.. input.Taken], FoundationKeep = Elsa.Workflows.Engine.Durable.ParkKeepReason.Arrived
            };
        }
        if (roots is not null)
            return SettleRootDeletion(input) ?? SettleRootTimedJob(input) ?? (RootRefusal(input) is { } reason
                ? RefuseRootInput(input, reason) : null);
        if (message.Kind == Elsa.Workflows.Engine.Durable.Kinds.ParkExpiry)
            return ExpirePark(input);
        if (message.Kind == Elsa.Workflows.Engine.Durable.Kinds.Drain)
            return input.Row?.ParkRecovery is null ? ContinueDiscard(input) : ContinueRecover(input);
        if (message is { Kind: ActorCore.Kinds.Delete, Operator: { } deletion } && input.Row is { } deletionTarget)
        {
            var identity = store.FoundationIdentity(deletionTarget.Id, deletionTarget.Creation);
            if (!store.MatchesFoundationSelection(identity.Tenant, identity.Reference, deletion.Selection, requireTerminal: true))
                return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, deletionTarget, input.Taken, "StaleSelection");
        }
        if (message.Operator?.DeleteTarget is not null &&
            (input.Row is not { } intended || !store.MatchesThenDeleteTarget(intended, message)))
            return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, input.Row, input.Taken, "TargetMismatch");
        if (input.Row is { ParkDiscard: not null } draining)
        {
            if (message is { Kind: ActorCore.Kinds.Delete, Operator.Selection: { } deleteSelection })
                return TakeOverParkClear(input, draining, deleteSelection);
            return RefuseDuringResolution(input, draining);
        }
        if (message.Kind == ActorCore.Kinds.Terminate &&
            input.Row is { Status: Elsa.Workflows.Engine.Durable.InstanceStatus.Running, ParkRecovery: not null } liveRecovery &&
            store.FoundationTurnHeader(liveRecovery).Park is { } recoveryPark)
            return OpenParkTerminate(input, liveRecovery, recoveryPark);
        if (message is { Kind: ActorCore.Kinds.Delete, Operator.Selection: { } recoverySelection } &&
            input.Row is { Status: not Elsa.Workflows.Engine.Durable.InstanceStatus.Running, ParkRecovery: not null } endedRecovery)
            return TakeOverEndedRecovery(input, endedRecovery, recoverySelection);
        if (message.Operator is { DeleteTarget: not null } terminateDelete &&
            input.Row is { Status: not Elsa.Workflows.Engine.Durable.InstanceStatus.Running, ParkRecovery: not null } endedForDelete)
            return TakeOverEndedRecovery(input, endedForDelete, terminateDelete.Selection, thenDelete: true);
        if (input.Row is { ParkRecovery: not null } recovering &&
            message.Kind is ActorCore.Kinds.Recover or ActorCore.Kinds.Discard or ActorCore.Kinds.Delete or ActorCore.Kinds.Terminate)
            return RefuseDuringResolution(input, recovering);
        if (message.CascadeOrigin && !Elsa.Workflows.Engine.Durable.CreationProtocol.MatchesCascadeParent(input.Row, message))
            return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, input.Row, input.Taken, "WrongParent");
        if (message.Kind == ActorCore.Kinds.Discard && message.Operator is not null)
            return OpenDiscard(input);
        if (message.Kind == ActorCore.Kinds.Recover && message.Operator is not null)
            return OpenRecover(input);
        if (input.Row is { } terminalParent && SettlesEndedChildNotice(terminalParent, message))
        {
            if (ChildNoticeError(terminalParent, message) is { } noticeError)
                return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, terminalParent, input.Taken, noticeError);
            if (message.Payload is null) return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, terminalParent, input.Taken, "InvalidChildCompletion");
            try
            {
                if (message.Read<Elsa.Workflows.Engine.Durable.FoundationChildNotice>() is not { Final: true })
                    return new(input.Actor) { Consumed = [.. input.Taken], Status = terminalParent.Status };
            }
            catch (System.Text.Json.JsonException)
            {
                return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, terminalParent, input.Taken, "InvalidChildCompletion");
            }
            var children = Elsa.Workflows.Engine.Durable.ChildRegistry.Read(terminalParent.Children);
            children.Remove(new(message.Sender!, message.SenderCreation));
            return ParkCheckpoint(input, terminalParent, terminalParent with { Children = Elsa.Workflows.Engine.Durable.ChildRegistry.Write(children) });
        }
        if (input.Row is { ParkRecovery: not null, Status: not Elsa.Workflows.Engine.Durable.InstanceStatus.Running } endedDuringRecovery && !message.IsControl)
            return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, endedDuringRecovery, input.Taken, "Ended");
        if (input.Row is { ParkDiscarded: true } discarded && !message.IsControl)
            return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, discarded, input.Taken, "Ended");
        var parked = IsParked(input.Row);
        if (parked && CapturesParkArrival(delivery) &&
            input.Taken.All(item => item.Attempts < input.MaxAttempts || item.Message.Kind == Elsa.Workflows.Engine.Durable.Kinds.JobFinished))
        {
            var checkpoint = input.Row!;
            var revision = checked(checkpoint.Revision + 1);
            return new(input.Actor)
            {
                Expected = checkpoint.Revision, Row = checkpoint with { Revision = revision }, Revision = revision, Status = checkpoint.Status,
                Consumed = [.. input.Taken], FoundationKeep = Elsa.Workflows.Engine.Durable.ParkKeepReason.Arrived
            };
        }
        if (message.Kind == Elsa.Workflows.Engine.Durable.Kinds.JobDeadline)
            return TimeoutJob(input, message);
        if (delivery.IsWorkerJobCompletion && (delivery.JobDeadline is not null || parked) && input.Row is { } completedRow &&
            delivery.Original?.Read<Elsa.Workflows.Engine.Durable.JobTicket>() is { } ticket)
            return SettleJob(input, completedRow, message.Read<Elsa.Workflows.Engine.Durable.JobFinished>(), message.JobGeneration, ticket.Timer, cancel: false, keepCheckpoint: parked);
        if (message.Kind != ActorCore.Kinds.Delete && message.Operator is { Selection: { } selection } && input.Row is { } selected)
        {
            var identity = store.FoundationIdentity(selected.Id, selected.Creation);
            if (!store.MatchesFoundationSelection(identity.Tenant, identity.Reference, selection))
                return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, selected, input.Taken, "StaleSelection");
        }
        if (message is { Kind: ActorCore.Kinds.Delete, Operator: not null } && input.Row is { } ended)
        {
            var checkpoint = store.FoundationTurnHeader(ended);
            if (ended.Status == Elsa.Workflows.Engine.Durable.InstanceStatus.Running)
                return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, ended, input.Taken, "Protected");
            if (checkpoint.Park is not null)
                return message.Operator.Selection is null
                    ? Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, ended, input.Taken, "StaleSelection")
                    : OpenParkDelete(input, ended, checkpoint);
            var protection = DeletionRefusal(Header(checkpoint), ended.State, input.Services.Now);
            if (protection is not null)
                return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, ended, input.Taken, protection);

            var marker = Elsa.Workflows.Engine.Durable.CreationProtocol.Retire(ended, Elsa.Workflows.Engine.Durable.CascadeRegistry.ForRetirement(ended));
            return new(input.Actor)
            {
                Row = marker, Expected = ended.Revision, Revision = marker.Revision, Status = ended.Status,
                Consumed = [.. input.Taken], Journal = Elsa.Workflows.Engine.Durable.Json.Write(new[] { "delete" }), Delete = true, Unsubscribe = true
            };
        }
        if (message.Kind == ActorCore.Kinds.Terminate && input.Row is { } row && store.FoundationTurnHeader(row).Park is { } park)
            return OpenParkTerminate(input, row, park);
        if (message.Kind is ActorCore.Kinds.Recover or ActorCore.Kinds.Discard or ActorCore.Kinds.Delete)
            return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, input.Row, input.Taken, "ResolutionUnavailable");
        if (message.Operator?.DeleteTarget is not null && input.Row is { Status: not Elsa.Workflows.Engine.Durable.InstanceStatus.Running } endedThenDelete)
        {
            var header = Header(store.FoundationTurnHeader(endedThenDelete));
            var protection = DeletionRefusal(header, endedThenDelete.State, input.Services.Now);
            if (protection is not null)
                return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, endedThenDelete, input.Taken, protection);
            var outcome = ParkCheckpoint(input, endedThenDelete, endedThenDelete);
            if (endedThenDelete.Cascade is null)
                Elsa.Workflows.Engine.Durable.CascadeProtocol.Open(outcome, Elsa.Workflows.Engine.Durable.CascadeRegistry.From(endedThenDelete));
            return RetireAfterTerminate(delivery, endedThenDelete, outcome);
        }
        if (message.Kind == ActorCore.Kinds.Terminate && input.Row is { Status: not Elsa.Workflows.Engine.Durable.InstanceStatus.Running } terminal)
        {
            if (terminal.Cascade is not null || message.ActorAuthored || message.CascadeOrigin && terminal is { Children: null, Jobs: null })
                return new(input.Actor) { Consumed = [.. input.Taken], Status = terminal.Status };
            if (!message.CascadeOrigin) return null;
            var next = terminal with { Revision = checked(terminal.Revision + 1) };
            return Elsa.Workflows.Engine.Durable.CascadeProtocol.Open(new(input.Actor)
            {
                Row = next, Expected = terminal.Revision, Revision = next.Revision, Status = terminal.Status,
                Consumed = [.. input.Taken]
            }, Elsa.Workflows.Engine.Durable.CascadeRegistry.From(terminal));
        }
        if (message.Kind != ActorCore.Kinds.ChildFinished) return null;

        if (ChildNoticeError(input.Row, message) is { } error)
            return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, input.Row, input.Taken, error);
        return null;
    }

    private Elsa.Workflows.Engine.Durable.TurnOutcome TimeoutJob(Elsa.Workflows.Engine.Durable.TurnInput input, Elsa.Workflows.Engine.Durable.Message message)
    {
        var row = input.Row;
        if (!message.InboxKey.HasIssuedOrigin || row is null ||
            message.Sender != row.Id || message.SenderCreation != row.Creation)
            return new(input.Actor) { Consumed = [.. input.Taken], Status = row?.Status };
        var key = message.Read<Elsa.Workflows.Engine.Durable.JobDeadline>().Key;
        if (Elsa.Workflows.Engine.Durable.JobRegistry.Generation(row, key) is not { } generation)
            return new(input.Actor) { Consumed = [.. input.Taken], Status = row.Status };
        var (ticket, attempts) = store.FoundationJob(row.Id, row.Creation, key, generation);
        if (ticket is null && input.VolatileMessage(Elsa.Workflows.Engine.Durable.InboxKey.Ticket(row.Id, key, row.Creation, generation)) is { Kind: Elsa.Workflows.Engine.Durable.Kinds.Job } local)
            ticket = local.Read<Elsa.Workflows.Engine.Durable.JobTicket>();
        if (ticket is null || ticket.Timer != message.Id || ticket.Deadline != message.Due || attempts >= input.MaxAttempts)
            return new(input.Actor) { Consumed = [.. input.Taken], Status = row.Status };

        return SettleJob(input, row, new Elsa.Workflows.Engine.Durable.JobFinished(key, null, "timeout"), generation, null, cancel: true);
    }

    private Elsa.Workflows.Engine.Durable.TurnOutcome SettleJob(Elsa.Workflows.Engine.Durable.TurnInput input, Elsa.Workflows.Engine.Durable.InstanceRow row, Elsa.Workflows.Engine.Durable.JobFinished result,
        long generation, string? timer, bool cancel, bool keepCheckpoint = false, bool root = false)
    {
        var turn = new Elsa.Workflows.Engine.Durable.DurableTurn(input, foundation: true);
        if (cancel) turn.CancelJob(result.Key);
        else if (timer is not null && (root || store.HasStoredJobDeadline(row.Id, row.Creation, timer) ||
            input.VolatileMessage(Elsa.Workflows.Engine.Durable.InboxKey.Issued(timer)) is { Kind: Elsa.Workflows.Engine.Durable.Kinds.JobDeadline })) turn.Recall(timer);
        turn.ReportFoundationJobResult(result, generation);
        // The logical job remains pending until the actor applies or cancels this recorded result.
        var checkpoint = row with { Revision = turn.Revision };
        var outcome = turn.Outcome(row.Status);
        outcome.Header = row.FoundationInlineHeader;
        turn.Seal(outcome, checkpoint, input.State, PendingJournal(input.Pending));
        if (keepCheckpoint)
        {
            // A parked job's conversion only replaces its counted ticket. A later Park arrival consumes the result.
            outcome.Row = null;
            outcome.Expected = null;
        }
        return outcome;
    }

    private static string? ChildNoticeError(Elsa.Workflows.Engine.Durable.InstanceRow? parent, Elsa.Workflows.Engine.Durable.Message message)
    {
        if (parent is null || message.Target.Id != parent.Id || message.TargetCreation != parent.Creation ||
            message.Sender is not { } child || !Elsa.Workflows.Engine.Durable.CreationProtocol.HasTerminalNoticeId(message, child, message.SenderCreation))
            return "InvalidChildCompletion";
        if (Elsa.Workflows.Engine.Durable.ChildRegistry.Read(parent.Children).Contains(new(child, message.SenderCreation))) return null;
        if (message.Payload is null) return "InvalidChildCompletion";
        try
        {
            var notice = message.Read<Elsa.Workflows.Engine.Durable.FoundationChildNotice>();
            if (notice is { Final: true, Status: Elsa.Workflows.Engine.Durable.InstanceStatus.Finished or Elsa.Workflows.Engine.Durable.InstanceStatus.Cancelled or Elsa.Workflows.Engine.Durable.InstanceStatus.Faulted } &&
                notice.Child == child && notice.Creation == message.SenderCreation)
                return "UnknownChildCreation";
        }
        catch (System.Text.Json.JsonException) { }
        return "InvalidChildCompletion";
    }

    public async ValueTask<Elsa.Workflows.Engine.Durable.TurnOutcome> TurnAsync(Elsa.Workflows.Engine.Durable.TurnInput input)
    {
        var header = roots is null
            ? input.Row is { } row ? Header(store.FoundationTurnHeader(row)) : StartHeader(input)
            : input.Row is { } running ? RootHeader(running) : RootStartHeader(input);
        var delivery = input.Taken[input.From];
        var ambient = TurnAmbient(input, header, delivery);
        var handler = RootActor(header.Type)
            ?? throw new InvalidOperationException("The actor type is not registered on this owner.");
        ActorTurn turn = handler is ActorCore.IActorContributions
            ? new ContributingTurn(this, input, header, ambient)
            : new ActorTurn(this, input, header, ambient);
        input.Started(input.Taken.Skip(input.From).Select(delivery => delivery.Message).ToArray(), turn.Now);
        if (turn is ContributingTurn contributing)
            await contributing.InvokeAsync(handler);
        else
            await handler.TurnAsync(turn, CancellationToken.None);

        var thenDelete = delivery.Message.Operator?.DeleteTarget is not null;
        if (thenDelete) turn.EnsureTerminated();
        var outcome = turn.Seal();
        if (outcome.Sent.Count + outcome.Held.Count(outcome.ConvertsHeldJobResult) > Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.MaxTurnSends)
            throw new InvalidOperationException($"A turn may send at most {Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.MaxTurnSends:N0} messages.");
        if (roots is not null) RequireRootOutcome(outcome, input.Row, delivery.Message);
        if (outcome.Row is { } nextRow)
        {
            var nextHeader = header with
            {
                Status = (ActorCore.ActorStatus)nextRow.Status,
                TypeData = outcome.Header?.TypeData ?? header.TypeData,
                Labels = outcome.Header?.Labels ?? header.Labels
            };
            var growth = ValidateTerminalEnvelope(handler, nextRow, nextHeader);
            if (roots is not null)
            {
                outcome.ClearsPrivateTimersOnEnd = issueSelf is not null &&
                    input.Row is { Status: Elsa.Workflows.Engine.Durable.InstanceStatus.Running } && nextRow.Status != Elsa.Workflows.Engine.Durable.InstanceStatus.Running;
                // Withholds can run before this turn has landed. Carry its own metadata in the owner's row.
                outcome.Row = nextRow with
                {
                    Suspended = IsRootControl(delivery.Message) && delivery.Message.Kind != Elsa.Workflows.Engine.Durable.Kinds.Terminate
                        ? delivery.Message.Kind == Elsa.Workflows.Engine.Durable.Kinds.Suspend : nextRow.Suspended,
                    FoundationDispatchHeader = new(nextHeader.Tenant, nextHeader.Ref.Id, new(nextHeader.TypeData, nextHeader.Labels), growth)
                    {
                        RefreshTerminal = nextRow.Status != Elsa.Workflows.Engine.Durable.InstanceStatus.Running
                    }
                };
            }
            if (nextRow.ParkCohort is { } cohort && (nextRow.Status != Elsa.Workflows.Engine.Durable.InstanceStatus.Running ||
                store.FirstUnheldRecoveryInput(nextRow, cohort, key =>
                    outcome.Consumed.Exists(input => input.Message.InboxKey == key) || outcome.Cancelled.Contains(key)) is null))
                outcome.Row = nextRow with { ParkCohort = null };
            if (nextRow.Status == Elsa.Workflows.Engine.Durable.InstanceStatus.Running && outcome.Header is not null)
                outcome.FoundationWithholds = handler.Withholds(nextHeader);
        }
        if (thenDelete && input.Row is { } prior) return FinishThenDelete(input, delivery, prior, header, outcome);
        if (roots is not null && delivery.Message.Kind == Elsa.Workflows.Engine.Durable.Kinds.Terminate)
            outcome.ReplyTo(delivery, "terminated");
        return outcome;
    }

    private Elsa.Workflows.Engine.Durable.TurnOutcome FinishThenDelete(Elsa.Workflows.Engine.Durable.TurnInput input, Elsa.Workflows.Engine.Durable.Delivery delivery, Elsa.Workflows.Engine.Durable.InstanceRow prior,
        ActorCore.ActorHeader header, Elsa.Workflows.Engine.Durable.TurnOutcome outcome)
    {
        var ended = outcome.Row ?? throw new InvalidOperationException("Terminate and delete requires an ended checkpoint.");
        var updated = header with
        {
            Status = (ActorCore.ActorStatus)ended.Status,
            TypeData = outcome.Header?.TypeData ?? header.TypeData,
            Labels = outcome.Header?.Labels ?? header.Labels
        };
        if (DeletionRefusal(updated, ended.State, input.Services.Now) is null)
            return RetireAfterTerminate(delivery, prior, outcome);
        outcome.ReplyTo(delivery, "terminated and kept");
        return outcome;
    }

    private static Elsa.Workflows.Engine.Durable.TurnOutcome RetireAfterTerminate(Elsa.Workflows.Engine.Durable.Delivery delivery, Elsa.Workflows.Engine.Durable.InstanceRow prior,
        Elsa.Workflows.Engine.Durable.TurnOutcome outcome)
    {
        outcome.ReplyTo(delivery, "deleted");
        outcome.Row = Elsa.Workflows.Engine.Durable.CreationProtocol.Retire(outcome.Row! with { Revision = prior.Revision });
        outcome.Journal = delivery.Message.Operator?.RootThenDelete == true
            ? """["delete"]""" : Elsa.Workflows.Engine.Durable.Json.Write(new { Outcome = "deleted", Operation = delivery.Message.Id });
        outcome.Header = null;
        outcome.Delete = outcome.Unsubscribe = true;
        return outcome;
    }

    private static long ValidateTerminalEnvelope(ActorCore.IActorType handler, Elsa.Workflows.Engine.Durable.InstanceRow row, ActorCore.ActorHeader header)
    {
        var growth = row.Status == Elsa.Workflows.Engine.Durable.InstanceStatus.Running ? handler.TerminalGrowth(header, row.State) : 0;
        // This is the built-in in-memory encoding. Keep enough space for the terminal registry even when the live row is smaller.
        var children = row.Children is null ? 0 : Elsa.Workflows.Engine.Durable.ChildRegistry.Read(row.Children).Count;
        var jobs = Elsa.Workflows.Engine.Durable.JobRegistry.Read(row.Jobs).Count;
        var registryBytes = Math.Max(Bytes(row.Children), children * (long)Elsa.Workflows.Engine.Durable.CascadeRegistry.ChildBytes)
            + Math.Max(Bytes(row.Jobs), jobs * (long)Elsa.Workflows.Engine.Durable.CascadeRegistry.JobBytes)
            + (row.Cascade?.Entries.StorageBytes ?? 0);
        var headerBytes = row.Status == Elsa.Workflows.Engine.Durable.InstanceStatus.Running ? HeaderLimits.VariableHeaderReserve
            : Bytes(header.TypeData) + header.Labels.Sum(label => Bytes(label.Key) + Bytes(label.Value));
        var bytes = TerminalHeaderReserve + registryBytes + headerBytes
            + Bytes(row.State) + Bytes(row.CustomHandles) + Bytes(row.CommitTimes) + Bytes(row.Model) + Bytes(row.Definition);
        if (growth < 0) throw new InvalidOperationException("An actor's terminal growth cannot be negative.");
        if (growth > TerminalEnvelopeLimit - bytes)
            throw new InvalidOperationException(FormattableString.Invariant(
                $"The state is too large to store: {bytes:N0} bytes and {growth:N0} more to end, over the limit of {TerminalEnvelopeLimit:N0} bytes."));

        return growth;

        static long Bytes(string? value) => value is null ? 0 : Encoding.UTF8.GetByteCount(value);
    }

    private object? TurnAmbient(Elsa.Workflows.Engine.Durable.TurnInput input, ActorCore.ActorHeader header, Elsa.Workflows.Engine.Durable.Delivery delivery)
    {
        if (local is { } host && input.Taken.Count - input.From == 1 &&
            (roots is null || HasPublicEventReplyRoute(delivery)) && delivery.Message.ReplyTo is { } address)
            return host.Requests.TakeLocalAmbient(address, host.Node, header.Tenant, input.Services.Now, AmbientDelivery(delivery.Message));
        return roots?.SupportsInlineStarts == true &&
            (delivery.Message.Start?.FoundationInlineTenant is not null || input.Row?.FoundationInlineBirth is not null)
            ? input.Ambient : null;
    }

    private static Elsa.Workflows.Engine.Durable.InboxKey AmbientDelivery(Elsa.Workflows.Engine.Durable.Message message) => message.EventMatch is { } match
        ? new(message.Target.Id, Elsa.Workflows.Engine.Durable.InboxKey.EventDeliveryScope,
            Elsa.Workflows.Engine.Durable.FoundationEventDelivery.HasDigest(message) ? message.EventStartAmbientKey ?? message.Id : match)
        : message.InboxKey;

    public ValueTask<object?> ExecuteJobAsync(string type, Elsa.Workflows.Engine.Durable.IJob job, CancellationToken cancellationToken)
        => ExecuteJobAsync(type, job, cancellationToken, null);

    internal ValueTask<object?> ExecuteJobAsync(string type, Elsa.Workflows.Engine.Durable.IJob job, CancellationToken cancellationToken,
        ActorCore.IActorType? approvedHost)
    {
        if (approvedHost is not null && (roots is null || approvedHost.Type != type))
            throw new NotSupportedException("A bound handler requires a root actor of its own type.");
        if (roots is not null)
        {
            if (rootJobHandle is null || RootActor(type) is not { } handler ||
                job is not Elsa.Workflows.Engine.Durable.JobContext { FoundationRoot: { } bound, Creation: 1 } ||
                (job.Deadline is not null) != rootTimedJobSettlement)
                throw new NotSupportedException("This root job needs a bound, registered actor reference.");
            return (approvedHost ?? handler).ExecuteJobAsync(new Job(new(bound.Reference), job, bound.Tenant), cancellationToken);
        }
        if (type != actor.Type)
            throw new NotSupportedException("The job ticket requires a different actor type.");
        var reference = store.FoundationJobReference(new(job.Instance.Id, job.Creation), type,
            (job as Elsa.Workflows.Engine.Durable.JobContext)?.FoundationInlineTenant);
        return actor.ExecuteJobAsync(new Job(new(reference), job), cancellationToken);
    }

    public Elsa.Workflows.Engine.Durable.TurnOutcome Park(Elsa.Workflows.Engine.Durable.InstanceRow? row, string address, IReadOnlyList<Elsa.Workflows.Engine.Durable.Delivery> taken,
        Elsa.Workflows.Engine.Durable.StartSpec? spec, string error)
        => Park(row, address, taken, spec, error, null);

    public Elsa.Workflows.Engine.Durable.TurnOutcome Park(Elsa.Workflows.Engine.Durable.InstanceRow? row, string address,
        IReadOnlyList<Elsa.Workflows.Engine.Durable.Delivery> taken, Elsa.Workflows.Engine.Durable.StartSpec? spec, string error, object? pending)
    {
        if (row is null && spec is not null && !HeaderLimits.FitsStart(spec.Model, spec.Definition, spec.Input))
            return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(address, null, taken, "StartHeaderTooLarge");

        var result = new Elsa.Workflows.Engine.Durable.TurnOutcome(address) { Expected = row?.Revision, Spec = spec, Consumed = [.. taken] };
        if (row is null && spec is null)
        {
            result.Status = null;
            return result;
        }
        var next = row ?? NewRow(address, spec!, taken.First(item => item.Message.Start is not null).Message);
        var running = next.Status == Elsa.Workflows.Engine.Durable.InstanceStatus.Running;
        next = next with
        {
            Status = running ? Elsa.Workflows.Engine.Durable.InstanceStatus.Faulted : next.Status,
            Fault = running ? BoundFaultText(error) : next.Fault,
            Revision = checked(next.Revision + 1),
            ParkRecovery = null,
            ParkCohort = null
        };
        result.Row = next;
        result.Status = next.Status;
        result.Revision = next.Revision;
        result.Unsubscribe = true;
        if (running || roots is not null && row?.Status == Elsa.Workflows.Engine.Durable.InstanceStatus.Faulted ||
            roots is null && row is not null && store.FoundationTurnHeader(row).Park is not null)
            result.FoundationKeep = Elsa.Workflows.Engine.Durable.ParkKeepReason.Consumed;
        result.Journal = pending is List<object> entries
            ? Elsa.Workflows.Engine.Durable.Json.Write((object[])[.. entries, "parked"])
            : Elsa.Workflows.Engine.Durable.Json.Write(new[] { "parked" });
        result.Header = next.FoundationInlineHeader ?? (row is null ? InitialHeader(next.Definition, spec!.Labels) : null);
        if (roots is not null)
        {
            if (row is null && taken is [{ Durable: false, Message: { FoundationRootBinding: { } binding } }]
                && next.FoundationInlineBirth is not null)
                result.Row = next with
                {
                    FoundationDispatchHeader = new(binding.Tenant, binding.Reference, result.Header!),
                    NextJobGeneration = rootJobHandle is null ? null : 0
                };
            else if (row is not null && issueSelf is { } issuer && taken is [{ Durable: true, Message: var retry }] &&
                Elsa.Workflows.Engine.Durable.FoundationInlineRetry.Matches(issuer, row, retry))
                result.FoundationKeep = Elsa.Workflows.Engine.Durable.ParkKeepReason.Arrived;
        }
        if (row?.ParkRecovery is { } recovery)
        {
            result.Cancelled.Add(recovery.Control);
            if (store.FoundationTurnHeader(row).Park is { } mark && store.FoundationExpiry(row) is { } expiry)
                result.Sent.Add(Elsa.Workflows.Engine.Durable.ParkDrainEnvelope.For(next, mark).Issue(next, checked(recovery.Serial + 1), expiryAt: expiry.At));
            return result;
        }
        if (running && next.Parent is not null)
        {
            var notice = Notice(next, null, final: false);
            if (roots?.SupportsChildren == true) result.FoundationRootChildSends = [notice];
            else result.Sent.Add(notice);
        }
        return result;
    }

    public Elsa.Workflows.Engine.Durable.TurnOutcome Write(Elsa.Workflows.Engine.Durable.InstanceRow row, object? state, object? pending) => new(row.Id)
    {
        Row = row, State = state ?? (row.FoundationNullState ? null : row.State), Status = row.Status, Revision = row.Revision,
        Header = row.FoundationInlineHeader ?? InitialHeader(row.Definition, null),
        Journal = PendingJournal(pending)
    };

    private static string? PendingJournal(object? pending) =>
        pending is List<object> entries ? Elsa.Workflows.Engine.Durable.Json.Write(entries) : null;

    private static string BoundFaultText(string error)
    {
        if (Encoding.UTF8.GetByteCount(error) <= MaxFaultTextBytes) return error;
        const string suffix = "…";
        Span<byte> prefix = stackalloc byte[MaxFaultTextBytes - 3];
        Encoding.UTF8.GetEncoder().Convert(error.AsSpan(), prefix, flush: true, out var chars, out _, out _);
        return string.Concat(error.AsSpan(0, chars), suffix);
    }

    private ActorCore.ActorHeader Header(Elsa.Workflows.Engine.Durable.InMemoryStore.ActorCheckpoint checkpoint)
    {
        var row = checkpoint.Row;
        var tenant = row.FoundationInlineBirth?.Tenant ?? store.FoundationIdentity(row.Id, row.Creation).Tenant;
        return new(new(checkpoint.Reference), row.Model, tenant, (ActorCore.ActorStatus)row.Status, row.Fault,
            Ref(tenant, row.Parent, row.ParentCreation), checkpoint.EndedAt, checkpoint.Header.TypeData, checkpoint.Header.Labels);
    }

    private ActorCore.ActorHeader StartHeader(Elsa.Workflows.Engine.Durable.TurnInput input)
    {
        var spec = input.Spec!;
        var tenant = spec.FoundationInlineTenant ?? store.FoundationIdentity(input.Actor, input.Creation).Tenant;
        var reference = store.ReferenceFor(tenant, new(input.Actor, input.Creation));
        return new(new(reference), spec.Model, tenant, ActorCore.ActorStatus.Running, null,
            Ref(tenant, spec.Parent, spec.ParentCreation), null, spec.Definition, StartLabels.Decode(spec.Labels));
    }

    private ActorCore.ActorRef? Ref(string tenant, string? id, long creation) =>
        store.FoundationReferenceOf(tenant, id, creation) is { } reference ? new(reference) : null;

    private static Elsa.Workflows.Engine.Durable.InstanceRow NewRow(string id, Elsa.Workflows.Engine.Durable.StartSpec spec, Elsa.Workflows.Engine.Durable.Message creator) =>
        new(id, spec.Model, spec.Definition, Elsa.Workflows.Engine.Durable.InstanceStatus.Running, "null", 0, spec.Parent, History: spec.History,
            Creation: spec.Creation?.Generation ?? 0, ParentCreation: spec.ParentCreation,
            StartIntent: Elsa.Workflows.Engine.Durable.CreationProtocol.Fingerprint(spec, creator.Kind, creator.Payload))
        {
            FoundationNullState = true,
            FoundationInlineBirth = spec.FoundationInlineTenant is { } tenant ? (tenant, creator.InboxKey) : null
        };

    // A new actor's header: its type data and the labels its start gave it.
    private static Elsa.Workflows.Engine.Durable.FoundationHeaderChange InitialHeader(string typeData, string? labels) =>
        new(typeData, StartLabels.Decode(labels));

    private static Elsa.Workflows.Engine.Durable.Message Notice(Elsa.Workflows.Engine.Durable.InstanceRow row, string? output, bool final) =>
        Elsa.Workflows.Engine.Durable.FoundationChildNotice.Create(row, output, final);

    private sealed class Job(ActorCore.ActorRef actor, Elsa.Workflows.Engine.Durable.IJob job, string? tenant = null) : ActorCore.IJob
    {
        public ActorCore.ActorRef Actor => actor;
        public string? Tenant => tenant;
        public string Key => job.Key;
        public string? Arguments => job.Arguments;
        public string AttemptId => job.AttemptId ?? throw new InvalidOperationException("A job execution needs an attempt.");
        public int AttemptNumber => job.AttemptNumber;
        public int FailedAttempts => job.FailedAttempts;
        public long? Deadline => job.Deadline;
    }
}
