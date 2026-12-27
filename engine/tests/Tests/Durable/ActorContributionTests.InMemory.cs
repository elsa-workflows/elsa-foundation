using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Partitions;
using Xunit;

namespace Elsa.Workflows.Engine.Tests.Durable;

public sealed partial class ActorContributionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_different_partitions_fence_cannot_write_or_delete_values(bool delete)
    {
        var (store, turn, creator) = Admit("recording", "recording", finished: true);
        var owner = (await store.TakeAsync(0, "owner", Defaults.Lease))!;
        var other = (await store.TakeAsync(1, "other", Defaults.Lease))!;
        var address = new CreationAddress(turn.Instance, 1);
        if (delete)
        {
            var start = new CommitBatch(0, owner.Epoch, owner.Position, Defaults.Lease, false, [turn], [], []);
            Assert.True((await store.CommitAsync(start)).Landed);
            turn = new TurnCommit(turn.Instance, CreationProtocol.Retire(turn.Row!), 1, [], [], [], [], [], "deleted", Delete: true);
        }
        var wrong = new CommitBatch(1, other.Epoch, other.Position, Defaults.Lease, false, [turn], [], []);
        var error = await Assert.ThrowsAsync<StoreException>(() => store.CommitAsync(wrong).AsTask());
        Assert.Equal(Failure.Definite, error.Failure);
        Assert.Equal(other.Position, store.Partitions[1].Position);
        Assert.Equal(delete ? 1 : 0, store.Journal.Count);
        Assert.Equal(delete ? 1 : 0, store.RecordedValuesFor(address).Length);
        Assert.Equal(delete, store.Instances.ContainsKey(turn.Instance));
        Assert.Equal(!delete, store.Messages.ContainsKey(creator));
    }

    [Fact]
    public async Task A_first_checkpoint_cannot_substitute_a_contributing_actor_for_the_admitted_counter()
    {
        var (store, turn, creator) = Admit("counter", "recording");
        var lease = (await store.TakeAsync(0, "owner", Defaults.Lease))!;
        var batch = new CommitBatch(0, lease.Epoch, lease.Position, Defaults.Lease, false, [turn], [], []);
        var error = await Assert.ThrowsAsync<StoreException>(() => store.CommitAsync(batch).AsTask());
        Assert.Equal(Failure.Definite, error.Failure);
        Assert.True(store.Messages.ContainsKey(creator));
        Assert.Empty(store.Instances);
        Assert.Empty(store.RecordedValuesFor(new(turn.Instance, 1)));
        Assert.Empty(store.Journal);
        Assert.Equal(lease.Position, store.Partitions[0].Position);
    }

    [Theory]
    [InlineData("recording")]
    [InlineData("counter")]
    public async Task A_replacement_owner_cannot_dispatch_another_actors_turn(string model)
    {
        var (store, turn, _) = Admit(model, model);
        var lease = (await store.TakeAsync(0, "original", Defaults.Lease))!;
        Assert.True((await store.CommitAsync(new(0, lease.Epoch, lease.Position, Defaults.Lease, false, [turn], [], []))).Landed);
        await store.ReleaseAsync(0, lease.Epoch);
        var called = false;
        Actor wrong = model == "recording" ? new Actor("counter", _ => called = true) : new Contributor(_ => called = true);
        var replacement = new ActorAdapter(store, wrong);
        var worker = new Worker("replacement", 0, store, replacement);
        await using var active = (await new DurableHost([worker]).ActivateAsync(0))!;
        var message = new Message("signal", new(turn.Instance), "signal", TargetCreation: 1);
        var input = new TurnInput(worker, new Slot { Row = store.Instances[turn.Instance], Loaded = true }, turn.Instance,
            [new Delivery(message, 2)], 0, null, 1);
        Assert.True(replacement.Command(input)?.CreationRefused);
        await Assert.ThrowsAsync<InvalidOperationException>(() => replacement.TurnAsync(input).AsTask());
        Assert.False(called);
    }

    private static (InMemoryStore Store, TurnCommit Turn, InboxKey Creator) Admit(string model, string checkpoint, bool finished = false)
    {
        var store = new InMemoryStore(2, () => 1);
        _ = new ActorAdapter(store, new Actor("counter", _ => { }));
        _ = new ActorAdapter(store, new Contributor(_ => { }));
        var target = InstanceRef.In(0, "actor");
        var spec = new StartSpec(model, "data", Creation: new(1, 0, "start"));
        var creator = new Message("start", target, Kinds.Start, Start: spec, TargetCreation: 1);
        Assert.NotNull(store.AdmitFoundationStart("tenant", creator));
        var row = new InstanceRow(target.Id, checkpoint, "data", finished ? InstanceStatus.Finished : InstanceStatus.Running,
            "null", 1, null, Creation: 1, StartIntent: CreationProtocol.Fingerprint(spec));
        var turn = new TurnCommit(target.Id, row, null, [creator.InboxKey], [], [], [], [], "started");
        if (checkpoint == "recording")
        {
            var buffer = new TurnContributions.Builder();
            buffer.Add(Omission);
            turn = turn with { Contributions = buffer.Seal(row) };
        }
        return (store, turn, creator.InboxKey);
    }
}
