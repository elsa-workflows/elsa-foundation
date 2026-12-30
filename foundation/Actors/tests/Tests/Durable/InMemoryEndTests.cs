using Elsa.Actors.Addressing;
using Elsa.Actors.Durable;
using Xunit;
using Contract = Elsa.Actors.Core;

namespace Elsa.Actors.Tests.Durable;

public sealed class InMemoryEndTests : IAsyncDisposable
{
    private readonly InMemoryStore _store;
    private readonly Worker _owner;
    private long _now = 10_000;

    public InMemoryEndTests()
    {
        _store = new(1, () => _now);
        var issuer = new FoundationSelfIssuer(seed => FoundationSelfSend.Handle(new byte[32], seed));
        _owner = Worker.ForNode("owner", _store, new ActorAdapter(new StoresEveryEnd(), new Impatient(), issuer),
            new WorkerOptions { Monotonic = () => _now, Partitions = 1 });
    }

    public ValueTask DisposeAsync() => _owner.DisposeAsync();

    [Fact]
    public async Task An_actor_that_ends_while_a_timer_is_left_in_memory_is_stored_without_that_timer()
    {
        var (actor, result) = await EndAsync();

        Assert.Equal(new InlineRootResult(InlineRootDisposition.Committed, InstanceStatus.Cancelled), result);
        Assert.Equal(InstanceStatus.Cancelled, _store.Instances[actor].Status);
        Assert.Empty(_store.Messages);
        Assert.Equal(0, _owner.InboxCountOf(actor));
    }

    [Fact]
    public async Task An_actor_whose_end_the_store_refuses_is_parked_with_the_timer_that_was_left()
    {
        _store.Refuses = row => row.Status == InstanceStatus.Cancelled;

        var (actor, result) = await EndAsync();

        Assert.Equal(new InlineRootResult(InlineRootDisposition.Committed, InstanceStatus.Faulted), result);
        Assert.Equal(actor, Assert.Single(_store.Messages).Value.Message.Target.Id);
        Assert.Equal(1, _owner.InboxCountOf(actor));
    }

    /// <summary>Runs the actor until its end is stored, which is before its second timer is due.</summary>
    private async Task<(string Actor, InlineRootResult Result)> EndAsync()
    {
        await _owner.GainSetAsync([0], default);
        var start = Start(_store);
        var stored = _owner.TryPlaceQualifiedInlineStart(0, "tenant_run", start.Start! with { Creation = null }, new object(), null, null, _ => start)!.Value.Receipt;

        while (!_owner.Unwritten.Contains(start.Target.Id)) await _owner.RunAsync();
        _now += 100;
        while (!stored.IsCompleted) await _owner.RunAsync();
        return (start.Target.Id, await stored);
    }

    private static Message Start(InMemoryStore store)
    {
        var target = InstanceRef.In(0, "tenant_run");
        return FoundationRootCreator.Create(target, "run", FoundationRootCreator.OperationDigest("run"),
            new StartSpec(Impatient.Name, "", null, Ephemeral: true), null, null)
            with { FoundationRootBinding = (target.Id, "tenant", store.ReferenceFor("tenant", new(target.Id, 1))) };
    }

    /// <summary>Waits for two timers and gives up when the first one is due.</summary>
    private sealed class Impatient : Contract.IActorType
    {
        public const string Name = "impatient";
        public string Type => Name;
        public bool Withholds(Contract.ActorHeader header) => false;

        public ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken cancellationToken)
        {
            if (turn.State is not null)
            {
                turn.End(Contract.ActorStatus.Cancelled);
                return default;
            }

            turn.State = "{}";
            turn.Send(turn.Header.Ref, "tick", dueAt: turn.Now + 100);
            turn.Send(turn.Header.Ref, "tick", dueAt: turn.Now + 200);
            return default;
        }

        public ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Contract.RestorePlan RestoreWaits(Contract.ActorHeader header, string state) => throw new NotSupportedException();
        public long TerminalGrowth(Contract.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(Contract.ActorHeader header, string state, long now) => false;
    }

    /// <summary>A store that also records the end of an actor that never left the memory, as the one for Test Runs does.</summary>
    private sealed class StoresEveryEnd : IRootDispatchHeaders
    {
        public Func<StartSpec, object, bool> ValidateInlineMaterial => (_, _) => true;
        public bool AllowsWriteFreeInlineCompletion(string tenant) => false;
        public (string Tenant, string Reference) Creator(Message creator) =>
            (creator.FoundationRootBinding!.Value.Tenant, creator.FoundationRootBinding.Value.Reference);
        public FoundationDispatchHeader Checkpoint(InstanceRow row) => row.FoundationDispatchHeader!;
    }
}
