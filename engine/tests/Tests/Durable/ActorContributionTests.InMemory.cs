using Elsa.Actors.Addressing;
using Elsa.Actors.Storage;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Partitions;
using Elsa.Workflows.Engine.Persistence.InMemory.Testing;
using Xunit;
using ActorCore = Elsa.Actors.Core;
using ActorValueRecord = Elsa.Workflows.Engine.Core.ActorValueRecord;

namespace Elsa.Workflows.Engine.Tests.Durable;

public sealed partial class ActorContributionTests
{
    [Fact]
    public async Task A_mapper_and_a_reader_cannot_change_published_rows()
    {
        var retained = new MutableRow([7]);
        var mapping = InMemoryContributionMapping.For<ActorValueRecord, MutableRow>(WorkflowContributions.Value,
            new Mapper((_, _, rows) => rows.Stage(retained)));
        var (store, turn, _) = Admit("recording", "recording", mapping: mapping);
        var lease = (await store.TakeAsync(0, "owner", Defaults.Lease))!;
        var batch = new CommitBatch(0, lease.Epoch, lease.Position, Defaults.Lease, false, [turn], [], []);
        Assert.True((await store.CommitAsync(batch)).Landed);

        retained.Payload[0] = 8;
        var address = new CreationAddress(turn.Instance, 1);
        var read = Assert.Single(store.ContributionRowsFor<MutableRow>(address));
        Assert.Equal(7, read.Payload[0]);
        read.Payload[0] = 9;
        Assert.Equal(7, Assert.Single(store.ContributionRowsFor<MutableRow>(address)).Payload[0]);
    }

    [Fact]
    public async Task A_mapper_cannot_omit_the_second_contribution_after_staging_two_rows_for_the_first()
    {
        var mapping = InMemoryContributionMapping.For<ActorValueRecord, MutableRow>(WorkflowContributions.Value,
            new Mapper((_, context, rows) =>
            {
                if (context.Ordinal != 1) return;
                rows.Stage(new MutableRow([1]));
                rows.Stage(new MutableRow([2]));
            }));
        var (store, turn, creator) = Admit("recording", "recording", mapping: mapping);
        var buffer = new TurnContributions.Builder();
        buffer.Add(WorkflowRules, Omission);
        buffer.Add(WorkflowRules, Omission with { Key = "second" });
        turn = turn with { Contributions = buffer.Seal(turn.Row!) };
        var lease = (await store.TakeAsync(0, "owner", Defaults.Lease))!;
        var batch = new CommitBatch(0, lease.Epoch, lease.Position, Defaults.Lease, false, [turn], [], []);

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.CommitAsync(batch).AsTask());
        Assert.Empty(store.ContributionRowsFor<MutableRow>(new(turn.Instance, 1)));
        Assert.True(store.Messages.ContainsKey(creator));
        Assert.Empty(store.Instances);
        Assert.Empty(store.Journal);
        Assert.Equal(lease.Position, store.Partitions[0].Position);
    }

    [Fact]
    public async Task A_mapper_cannot_retake_the_partition_while_staging()
    {
        InMemoryStore? target = null;
        var mapping = InMemoryContributionMapping.For<ActorValueRecord, MutableRow>(WorkflowContributions.Value,
            new Mapper((_, _, rows) =>
            {
                rows.Stage(new MutableRow([1]));
                _ = target!.TakeAsync(0, "owner", Defaults.Lease);
            }));
        var (store, turn, creator) = Admit("recording", "recording", mapping: mapping);
        target = store;
        var lease = (await store.TakeAsync(0, "owner", Defaults.Lease))!;
        var batch = new CommitBatch(0, lease.Epoch, lease.Position, Defaults.Lease, false, [turn], [], []);

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.CommitAsync(batch).AsTask());
        Assert.Empty(store.ContributionRowsFor<MutableRow>(new(turn.Instance, 1)));
        Assert.True(store.Messages.ContainsKey(creator));
        Assert.Empty(store.Instances);
        Assert.Empty(store.Journal);
        Assert.Equal(lease.Position, store.Partitions[0].Position);
        Assert.Equal(lease.Epoch, store.Partitions[0].Epoch);
        Assert.NotNull(await store.TakeAsync(0, "owner", Defaults.Lease));
    }

    private sealed record MutableRow(byte[] Payload) : IInMemoryContributionRow
    {
        public IInMemoryContributionRow Snapshot() => new MutableRow([.. Payload]);
    }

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
        var replacement = new ActorAdapter(store, wrong,
            supported: WorkflowContributions.Supported, mappings: InMemoryWorkflowContributions.Supported);
        var worker = new Worker("replacement", 0, store, replacement);
        await using var active = (await new DurableHost([worker]).ActivateAsync(0))!;
        var message = new Message("signal", new(turn.Instance), "signal", TargetCreation: 1);
        var input = new TurnInput(worker, new Slot { Row = store.Instances[turn.Instance], Loaded = true }, turn.Instance,
            [new Delivery(message, 2)], 0, null, 1);
        Assert.True(replacement.Command(input)?.CreationRefused);
        await Assert.ThrowsAsync<InvalidOperationException>(() => replacement.TurnAsync(input).AsTask());
        Assert.False(called);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Only_a_matching_worker_can_inspect_and_settle_a_pending_job_after_takeover(bool expired)
    {
        long now = 1;
        var (store, turn, _) = Admit("recording", "recording", clock: () => now);
        var hold = true;
        var completed = new List<ActorCore.JobFinished>();
        var arguments = new List<string?>();
        var recorder = new Contributor(input =>
        {
            foreach (var message in input.Inbox)
            {
                if (message.Kind == ActorCore.Kinds.Start)
                {
                    ((ActorCore.IActorContributionSink)input).Add(Omission);
                    input.StartJob("pending", "recorder arguments", expired ? TimeSpan.FromSeconds(1) : null);
                }
                if (message.Kind == ActorCore.Kinds.JobFinished)
                    completed.Add(Json.Read<ActorCore.JobFinished>(message.Payload!));
            }
        })
        {
            Hold = () => hold,
            RunJob = job => { arguments.Add(job.Arguments); return "done"; }
        };
        await Pump(store, "original", recorder);
        var pending = Assert.Single(store.Messages.Values, row => !row.Done && row.Message.Kind == Kinds.Job);
        var checkpoint = store.Instances[turn.Instance];
        Assert.Single(store.RecordedValuesFor(new(turn.Instance, 1)));
        Assert.Empty(arguments);

        var callbacks = new List<string>();
        var counter = new Actor("counter", _ => callbacks.Add("turn"))
        {
            Hold = () => { callbacks.Add("withholds"); return false; },
            RunJob = _ => { callbacks.Add("job"); return "wrong"; }
        };
        now += 1_001;
        await Pump(store, "replacement", counter);
        Assert.Empty(callbacks);
        Assert.Equal(checkpoint, store.Instances[turn.Instance]);
        Assert.False(store.Messages[pending.Message.InboxKey].Done);
        if (expired) Assert.Single(store.Messages.Values, row => !row.Done && row.Message.Kind == Kinds.JobDeadline);

        hold = false;
        await Pump(store, "recovery", recorder);
        var result = Assert.Single(completed);
        Assert.Equal("pending", result.Key);
        if (expired)
        {
            Assert.Empty(arguments);
            Assert.Equal("timeout", result.Error);
        }
        else
        {
            Assert.Equal(["recorder arguments"], arguments);
            Assert.Null(result.Error);
            Assert.Equal("done", Json.Read<string>(result.Result!));
        }
        Assert.Single(store.RecordedValuesFor(new(turn.Instance, 1)));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Keyed_start_survives_takeover_before_its_first_checkpoint(bool reuse, bool suspect)
    {
        var store = new InMemoryStore(1, () => 1);
        var counter = new Actor("counter", input => input.End(ActorCore.ActorStatus.Finished));
        var offers = 0;
        var recorder = new Contributor(input =>
        {
            offers++;
            ((ActorCore.IActorContributionSink)input).Add(Omission);
        });
        _ = new ActorAdapter(store, recorder, supported: WorkflowContributions.Supported, mappings: InMemoryWorkflowContributions.Supported);
        if (reuse)
        {
            Assert.Equal(FoundationKeyAdmission.Outcome.Accepted, Start("prior", counter.Type).Outcome);
            await Pump(store, "prior", counter);
            var prior = Assert.Single(store.Instances).Value;
            var lease = (await store.TakeAsync(0, "cleanup", Defaults.Lease))!;
            var delete = new TurnCommit(prior.Id, CreationProtocol.Retire(prior), prior.Revision, [], [], [], [], [], "deleted", Delete: true);
            Assert.True((await store.CommitAsync(new(0, lease.Epoch, lease.Position, Defaults.Lease, false, [delete], [], []))).Landed);
            await store.ReleaseAsync(0, lease.Epoch);
        }

        var start = Start("start", recorder.Type);
        Assert.Equal(FoundationKeyAdmission.Outcome.Accepted, start.Outcome);
        var address = store.FoundationTarget("tenant", start.Reference)!;
        var pending = Assert.Single(store.Messages.Values, row => !row.Done && row.Message.Start is not null);
        if (suspect)
        {
            var previous = (await store.TakeAsync(0, "interrupted", Defaults.Lease))!;
            var seen = new CommitBatch(0, previous.Epoch, previous.Position, Defaults.Lease, false, [], [pending.Message.InboxKey], []);
            Assert.True((await store.CommitAsync(seen)).Landed);
            Assert.Equal(previous.Epoch, pending.Seen);
            await store.ReleaseAsync(0, previous.Epoch);
        }
        var seenBefore = pending.Seen;
        await Pump(store, "replacement", counter);
        Assert.True(store.Messages.TryGetValue(pending.Message.InboxKey, out var saved) && !saved.Done);
        Assert.Equal(0, saved.Trial);
        Assert.Equal(0, saved.Attempts);
        Assert.True(saved.Seen > seenBefore);
        Assert.Empty(store.RecordedValuesFor(address));
        Assert.Equal(start with { Outcome = FoundationKeyAdmission.Outcome.Duplicate }, Start("start", recorder.Type));

        await Pump(store, "recovery", recorder);
        Assert.Equal(1, offers);
        Assert.Equal(address.Creation, store.Instances[address.Id].Creation);
        Assert.Equal(start.Reference, Assert.Single(store.RecordedValuesFor(address)).Context.Reference);

        FoundationKeyAdmission.Receipt Start(string id, string model) =>
            store.AdmitFoundationKey("tenant", "key", id, Kinds.Start, null, new(model, "data"), null, TimeSpan.Zero);
    }

    [Fact]
    public async Task Waiting_for_a_registered_owner_does_not_block_local_work_or_leave_unknown_starts_pending()
    {
        var store = new InMemoryStore(1, () => 1);
        _ = new ActorAdapter(store, new Contributor(_ => { }),
            supported: WorkflowContributions.Supported, mappings: InMemoryWorkflowContributions.Supported);
        foreach (var model in new[] { "recording", "unknown", "counter" })
        {
            var receipt = store.AdmitFoundationKey("tenant", model, "start", Kinds.Start, null, new(model, "data"), null, null);
            Assert.Equal(FoundationKeyAdmission.Outcome.Accepted, receipt.Outcome);
        }

        await Pump(store, "local", new Actor("counter", input => input.End(ActorCore.ActorStatus.Finished)));
        Assert.Equal("counter", Assert.Single(store.Instances).Value.Model);
        Assert.Equal("recording", Assert.Single(store.Messages.Values, row => !row.Done).Message.Start?.Model);
    }

    private static Task Pump(InMemoryStore store, string node, Actor actor) =>
        Pump(store, node, new ActorAdapter(store, actor,
            supported: WorkflowContributions.Supported, mappings: InMemoryWorkflowContributions.Supported));

    private static async Task Pump(InMemoryStore store, string node, ActorAdapter adapter)
    {
        var worker = new Worker(node, 0, store, adapter);
        await using var active = (await new DurableHost([worker]).ActivateAsync(0))!;
        for (var pass = 0; pass < 10; pass++)
        {
            await active.WokenAsync(null);
            await active.RunAsync();
        }
    }

    [Theory]
    [InlineData("recording")]
    [InlineData("counter")]
    public async Task A_job_ticket_for_another_type_cannot_enter_the_handler(string ticketType)
    {
        var (store, turn, _) = Admit("recording", "recording");
        var called = false;
        var adapter = new ActorAdapter(store, new Actor("counter", _ => { }) { RunJob = _ => called = true });
        var job = new JobContext(new(turn.Instance), "pending", "recorder arguments", 1, 1, null);
        await Assert.ThrowsAsync<NotSupportedException>(() => adapter.ExecuteJobAsync(ticketType, job, default).AsTask());
        Assert.False(called);
    }

    private static (InMemoryStore Store, TurnCommit Turn, InboxKey Creator) Admit(string model, string checkpoint,
        bool finished = false, Func<long>? clock = null, InMemoryContributionMapping? mapping = null)
    {
        var store = new InMemoryStore(2, clock ?? (() => 1));
        _ = new ActorAdapter(store, new Actor("counter", _ => { }));
        _ = new ActorAdapter(store, new Contributor(_ => { }),
            supported: WorkflowContributions.Supported, mappings: mapping is null ? InMemoryWorkflowContributions.Supported : [mapping]);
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
            buffer.Add(WorkflowRules, Omission);
            turn = turn with { Contributions = buffer.Seal(row) };
        }
        return (store, turn, creator.InboxKey);
    }
}
