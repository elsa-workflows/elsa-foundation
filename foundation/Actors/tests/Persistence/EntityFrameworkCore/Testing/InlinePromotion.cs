using Elsa.Actors.Admissions;
using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Drives the physical owner and observes the evidence attached to an inline start and its first commit.</summary>
public static class InlinePromotion
{
    public const string JobDeadline = Kinds.JobDeadline;
    public const string Recover = Kinds.Recover;
    public const short ParkArrival = (short)ParkKeepReason.Arrived;
    public const short ParkConsumed = (short)ParkKeepReason.Consumed;

    public static Task<ActorIssuer> ReadIssuerAsync(ActorDb db, CancellationToken token) => StoreIssuer.ReadAsync(db, token);

    /// <summary>Commits <paramref name="turn"/> as the owner of its partition, through <paramref name="store"/>, which must be new. False when nothing of it is stored.</summary>
    public static async Task<bool> CommitAsync(StoreProbe store, ActorCore.BoundScope scope, TurnCommit turn, PartitionFence fence, TimeSpan lease,
        ProtectRootStartAsync protect, CancellationToken token)
    {
        await store.PrepareOwnerAsync(token);
        await store.Physical.EnableInlinePromotionAsync(scope, (_, _) => true, protect, receiptWindow: TimeSpan.FromHours(1), token);
        store.BindWorkerNode();
        var result = await store.CommitAsync(new(fence.Partition, fence.Epoch, fence.Position, lease, HandOver: false, [turn], [], []), token);
        return result is { Landed: true, InlineRefusals: null };
    }

    public static IEnumerable<(TurnCommit Turn, string Description)> InvalidStartCommands(TurnCommit turn)
    {
        yield return (turn with { Command = null }, "a commit without a command");
        yield return (turn with { Command = new ContinueActor([]) }, nameof(ContinueActor));
    }

    public static (Message Creator, TurnCommit Turn) Sealed(ActorIssuer issuer, ActorCore.BoundScope scope, string actorType,
        string operation, long revision, TimeSpan lease)
    {
        var address = InstanceRef.In(0, scope.Tenant + "_" + Guid.NewGuid().ToString("N"));
        var reference = FoundationRootCreator.ReferenceFor(issuer.Key, scope.Tenant, new(address.Id, 1));
        var storedOperation = PreparedStartRules.InlineOperation(operation);
        var creator = FoundationRootCreator.Create(address, storedOperation, FoundationRootCreator.OperationDigest(storedOperation),
            new StartSpec(actorType, "sealed", Ephemeral: true) { FoundationInlineTenant = scope.Tenant }, null, null)
            with { FoundationRootBinding = (address.Id, scope.Tenant, reference) };
        var header = new FoundationHeaderChange("selected-model", new Dictionary<string, string> { ["definition"] = "sealed" });
        var row = new InstanceRow(address.Id, actorType, "sealed", InstanceStatus.Running, """{"wait":true}""", revision,
            Parent: null, StateVersion: 1, Creation: 1,
            StartIntent: CreationProtocol.Fingerprint(creator.Start, creator.Kind, creator.Payload))
        {
            FoundationInlineBirth = (scope.Tenant, creator.InboxKey),
            FoundationDispatchHeader = new(scope.Tenant, reference, header),
            NextJobGeneration = 0
        };
        var wait = new SubscriptionRow(scope.Tenant + "_event", address.Id, "resume", Creation: 1) { Tenant = scope.Tenant };
        return (creator, new(address.Id, row, null, [], [], [], [wait], [], """["start","waiting"]""")
            { Header = header, Command = new StoreInMemoryActor(new(creator, () => lease)) });
    }

    public static Task PrepareAsync(this InlineRootRequests requests, StoreProbe store, CancellationToken token) =>
        requests.PrepareAsync(store.Physical, group: 0, requests.CommitOwners, token);

    public static void Attach(this InlineRootRequests requests, StoreProbe store, OwnerDriver owner, Action<InstanceRef> wake) =>
        requests.Attach(store.Physical, new InlineStartOwner(owner.Worker), wake);

    public static Func<CancellationToken, Task<NodeBeat?>> Heartbeat(this OwnerDriver owner, StoreProbe store, TimeSpan lease) =>
        new NodeHeartbeat(owner.Node, store.WorkerStore, [owner.Worker], lease, lease).BeatAsync;

    public static Task DrainEnteredTurnsAsync(this OwnerDriver owner, CancellationToken token) => owner.Worker.DrainEnteredTurnsAsync(token);
    public static int QueuedInlineRootCount(this OwnerDriver owner) => owner.Worker.QueuedInlineRootCount;

    public enum Disposition { WriteFree, Committed, Refused, OwnershipLost }
    public readonly record struct Result(Disposition Disposition, InstanceStatus? Status, ActorCore.RefusalReason? RefusalReason = null);

    // Poll the worker's own task. A continuation projecting its result can complete on a later pass.
    public sealed record Queued(ActorCore.ActorRef Reference, Task Completion, Task<Result> Outcome);

    public static Queued? QueueInlineRoot(this StoreProbe store, OwnerDriver owner, string operation, ActorCore.StartSpec start, object material) =>
        store.Physical.QueueInlineRoot(new InlineStartOwner(owner.Worker), operation, start, material) is { } queued
            ? new(queued.Reference, queued.Outcome, ObserveAsync(queued.Outcome)) : null;

    private static async Task<Result> ObserveAsync(Task<InlineRootResult> receipt)
    {
        var result = await receipt;
        return new(result.Disposition switch
        {
            InlineRootDisposition.WriteFree => Disposition.WriteFree,
            InlineRootDisposition.Committed => Disposition.Committed,
            InlineRootDisposition.Refused => Disposition.Refused,
            InlineRootDisposition.OwnershipLost => Disposition.OwnershipLost,
            _ => throw new InvalidOperationException("Unexpected inline disposition.")
        }, result.Status, result.RefusalReason);
    }

    public static (string Actor, string Tenant, string Reference)? Binding(this Message creator) => creator.FoundationRootBinding;
    public static bool StoresInMemoryActor(this TurnCommit turn) => turn.Command is StoreInMemoryActor;
    public static IReadOnlyList<Message>? ChildSends(this TurnCommit turn) => turn.FoundationRootChildSends;
    public static long? AuthoredRevision(Message sent) => FoundationSelfSend.AuthoredRevision(sent);
    public static IReadOnlyList<CreationAddress> Children(string children) => ChildRegistry.Read(children);
    public static InboxKey FailedStartKey(this StoreProbe store, string actor) => FailedStart.Key(store.Physical.RootSelfIssuer!, actor);

    public static async Task<long?> ParkRevisionAsync(ActorReads reads, FoundationReadCursor cursor, ActorCore.BoundScope scope,
        ActorCore.ActorRef actor, CancellationToken token)
    {
        var view = await reads.GetAsync(scope, actor, token);
        return RootSelection.OpenPark(cursor, view?.Selection, scope.Tenant, actor.Id)?.Revision;
    }

    public static (long ParentRevision, string ParentReference, string Child, int Partition)? VerifyChild(ActorIssuer issuer,
        string tenant, ActorCore.ActorRef actor, string issuance)
    {
        if (FoundationChildIssuance.Verify(issuer.Key, tenant, actor, issuance) is not { } issue) return null;
        var parent = FoundationRootCreator.ReferenceFor(issuer.Key, tenant, new(issue.Parent, 1));
        return (issue.ParentRevision, parent, issue.Child, issue.Fence().Partition);
    }

    public static int? PlaceInlineStart(string name, int[] eligible, RootAdmissionPressure pressure) =>
        RootAdmissionPressure.PlaceInlineStart(name, eligible, pressure);
}
