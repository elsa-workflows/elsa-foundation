using Elsa.Actors.Addressing;
using Elsa.Actors.Admissions;
using Elsa.Actors.Durable;
using Elsa.Actors.Partitions;
using Elsa.Actors.Testing;
using Xunit;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Actors.Tests.Admissions;

/// <summary>The host puts starts of "batch" in the first partition group, and leaves all others in the ordinary partitions.</summary>
public sealed class StartPlacementTests
{
    private const int Ordinary = 8, Group = 1;
    private const string Tenant = "tenant", Batch = "batch";
    private static readonly VpRange GroupRange = PartitionGroups.Range(Group, Ordinary);
    private static readonly ActorIssuer Issuer = new(new byte[32], Ordinary);
    private readonly RootAdmissionPressure _pressure = RootAdmissionPressure.CreateDefault(
        selectGroup: (_, start, _) => start.Definition == Batch ? Group : 0);

    [Fact]
    public async Task A_stored_start_goes_to_a_partition_of_the_group_that_the_host_selects()
    {
        for (var start = 0; start < 100; start++)
        {
            Assert.InRange(await PlaceAsync(Batch), GroupRange.Lo, GroupRange.Hi - 1);
            Assert.InRange(await PlaceAsync("order"), 0, Ordinary - 1);
        }
    }

    [Fact]
    public async Task A_start_avoids_the_full_partitions_of_its_group_and_never_leaves_the_group()
    {
        var open = GroupRange.Lo;
        _pressure.Refresh(Full(GroupRange.Lo + 1, GroupRange.Hi));
        for (var start = 0; start < 20; start++) Assert.Equal(open, await PlaceAsync(Batch));

        _pressure.Refresh(Full(GroupRange.Lo, GroupRange.Hi));
        var refusal = await Assert.ThrowsAsync<RootAdmissionRefused>(() => PlaceAsync(Batch));
        Assert.Equal(ActorCore.RefusalReason.InboxFull, refusal.Admission.Reason);
    }

    [Fact]
    public async Task A_first_turn_runs_on_a_local_owner_of_its_group_and_waits_in_the_store_when_there_is_none()
    {
        var requests = new InlineRootRequests(ActorTestScopes.Bind(Tenant), "workflow", (_, _) => true, (_, _) => new(true))
        {
            CommitOwners = 1, AtomicPrimaryProtection = (_, _, _, _) => new(true)
        };
        var store = new QueueingStore(_pressure);
        requests.Attach(store, Owner("host"), _ => { });
        Assert.Equal(InlineStartDisposition.Unavailable, (await StartAsync(Batch)).Disposition);
        Assert.Empty(store.Groups);

        requests.Attach(store, Owner("host-group-1"), _ => { });
        await StartAsync(Batch);
        await StartAsync("order");
        await StartAsync(Batch);

        Assert.Equal([Group, 0, Group], store.Groups);

        ValueTask<InlineStartOutcome> StartAsync(string definition) =>
            requests.StartCommittedAsync(Guid.NewGuid().ToString("N"), new("workflow", definition), new object(), default);
    }

    private async Task<int> PlaceAsync(string definition)
    {
        var spec = new StartSpec("workflow", definition);
        using var attempt = _pressure.BeginStart(Tenant, spec);
        var (_, root) = await RootStartAdmission.PlaceAsync(new(Tenant, "start", spec), Issuer, attempt, _ => Task.FromResult<string?>(null), default);
        return root!.Creator.Target.Partition;
    }

    private static Dictionary<int, int> Full(int from, int to) => Enumerable.Range(from, to - from).ToDictionary(partition => partition, _ => int.MaxValue);

    private static InlineStartOwner Owner(string node) =>
        new(Worker.ForNode(node, new InMemoryStore(1, () => 0), new ActorAdapter(new Unread(), new Workflow())));

    private sealed class Unread : IRootDispatchHeaders
    {
        public (string Tenant, string Reference) Creator(Message creator) => throw new NotSupportedException();
        public FoundationDispatchHeader Checkpoint(InstanceRow row) => throw new NotSupportedException();
    }

    private sealed class Workflow : ActorCore.IActorType
    {
        public string Type => "workflow";
        public bool Withholds(ActorCore.ActorHeader header) => false;
        public ValueTask TurnAsync(ActorCore.IActorTurn turn, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ActorCore.RestorePlan RestoreWaits(ActorCore.ActorHeader header, string state) => throw new NotSupportedException();
        public long TerminalGrowth(ActorCore.ActorHeader header, string state) => throw new NotSupportedException();
        public bool ProtectsDeletion(ActorCore.ActorHeader header, string state, long now) => throw new NotSupportedException();
    }

    /// <summary>Remembers for which group each start was given to an owner, and answers that it was committed.</summary>
    private sealed class QueueingStore(RootAdmissionPressure pressure) : IInlineRootStore
    {
        internal List<int> Groups { get; } = [];
        public RootAdmissionPressure AdmissionPressure => pressure;

        public Task EnableInlineRootsAsync(ActorCore.BoundScope scope, Func<StartSpec, object, bool> validate, ProtectRootStartAsync protect,
            TimeSpan receiptWindow, CancellationToken token, ActorCore.BoundScope? additionalScope, ProtectInlineCommitAsync? atomicPrimary,
            CommitGroup? commitGroup) => Task.CompletedTask;

        public (ActorCore.ActorRef Reference, Task<InlineRootResult> Outcome)? QueueInlineRoot(InlineStartOwner worker, string operationId,
            StartSpec start, object material, Action<InstanceRef>? wake, ActorCore.BoundScope? selectedScope, HeldRootRequest? held)
        {
            Groups.Add(worker.Group);
            return (new("actor"), Task.FromResult(new InlineRootResult(InlineRootDisposition.Committed, InstanceStatus.Finished)));
        }
    }
}
