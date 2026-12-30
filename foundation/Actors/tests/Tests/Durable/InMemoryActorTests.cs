using Elsa.Actors.Durable;
using Elsa.Actors.Storage;
using Xunit;

namespace Elsa.Actors.Tests.Durable;

/// <summary>Which turns a store writes as the first commit of an actor that was started in memory. It refuses any other turn.</summary>
public sealed class InMemoryActorTests
{
    private const string Workflow = "0/order-1";
    private static readonly Message Start = new("start", new(Workflow), Kinds.Start, Start: new("order", "order-v1", Ephemeral: true))
        { FoundationRootBinding = (Workflow, "tenant", "run-1") };
    private static readonly InMemoryStart Origin = new(Start, () => TimeSpan.FromSeconds(5));
    private static readonly FoundationHeaderChange Header = new("order-v1", new Dictionary<string, string>());

    // The actor had two turns in memory. This is the third.
    private static readonly InstanceRow Before = new(Workflow, "order", "order-v1", InstanceStatus.Running, """{"paid":true}""", Revision: 2, Parent: null, Creation: 1)
    {
        NextJobGeneration = 0, FoundationDispatchHeader = new("tenant", "run-1", Header), FoundationInlineBirth = ("tenant", Start.InboxKey)
    };
    private static readonly InstanceRow Now = Before with { Revision = 3 };
    private static readonly Message Timer = Self("timer", due: 100);
    private static readonly Message Failing = Self("reply", due: null);

    private static Message Self(string kind, long? due) =>
        FoundationSelfSend.Create(Workflow, 1, FoundationSelfSend.Handle([1], kind), kind, payload: null, due);

    private static TurnCommit Stored(InstanceRow? row = null) =>
        new(Workflow, row ?? Now, null, [], [], [Timer], [], [], """["started","waiting"]""") { Header = Header, Command = new StoreInMemoryActor(Origin) };

    private static TurnCommit Parked(InMemoryPark park, InstanceRow row) =>
        new(Workflow, row with { Status = InstanceStatus.Faulted, Fault = "failed" }, null, [], [], [], [], [], """["parked"]""", Unsubscribe: true)
        {
            Header = Header, OpensPark = true, FoundationKept = new Dictionary<InboxKey, ParkKeepReason>(), Command = new StoreInMemoryActor(Origin) { Park = park }
        };

    private static readonly TurnCommit FailedLater = Parked(new(Before, [new(Timer, Failed: false), new(Failing, Failed: true)]), Now);
    private static readonly TurnCommit FailedOnStart =
        Parked(new(null, [new(Start, Failed: true)]), (Now with { Revision = 1 }).WithFoundationState(null));

    private static bool Covers(TurnCommit turn) => ((StoreInMemoryActor)turn.Command!).Covers(turn);

    [Fact]
    public void A_later_turn_that_writes_the_actor_with_what_it_waits_for_is_covered() => Assert.True(Covers(Stored()));

    [Fact]
    public void An_actor_that_failed_is_covered_with_the_messages_that_it_keeps()
    {
        Assert.True(Covers(FailedLater));
        Assert.True(Covers(FailedOnStart));
    }

    [Fact]
    public void A_turn_that_settles_a_stored_message_is_not_covered()
    {
        Assert.False(Covers(Stored() with { Consumed = [new("stored")] }));
        Assert.False(Covers(Stored() with { Done = [new("stored")] }));
        Assert.False(Covers(FailedLater with { Done = [new("stored")] }));
    }

    [Fact]
    public void A_turn_that_writes_another_actor_than_the_one_that_was_started_is_not_covered()
    {
        Assert.False(Covers(Stored(Now with { Definition = "order-v2" })));
        Assert.False(Covers(Stored(Now with { FoundationDispatchHeader = new("other-tenant", "run-1", Header) })));
        Assert.False(Covers(Stored(Now with { FoundationDispatchHeader = new("tenant", "run-2", Header) })));
        Assert.False(Covers(Stored() with { Expected = 2 }));
    }

    [Fact]
    public void An_actor_that_ended_is_covered_only_when_nothing_is_left_of_it()
    {
        foreach (var status in new[] { InstanceStatus.Finished, InstanceStatus.Cancelled })
        {
            var ended = Stored(Now with { Status = status }) with { Sent = [], Unsubscribe = true };

            Assert.True(Covers(ended));
            Assert.False(Covers(ended with { Sent = [Timer] }));
        }
    }

    [Fact]
    public void A_turn_that_failed_without_a_park_is_not_covered() =>
        Assert.False(Covers(FailedLater with { Command = new StoreInMemoryActor(Origin) }));

    [Fact]
    public void A_park_that_loses_the_last_state_of_the_actor_is_not_covered() =>
        Assert.False(Covers(FailedLater with { Row = FailedLater.Row!.WithFoundationState(null) }));

    [Fact]
    public void A_park_that_sends_or_waits_is_not_covered()
    {
        Assert.False(Covers(FailedLater with { Sent = [Timer] }));
        Assert.False(Covers(FailedOnStart with { Subscribed = [new("paid", Workflow, "wait")] }));
    }

    [Fact]
    public void A_first_turn_that_finished_or_waits_for_one_timer_can_share_its_commit()
    {
        var waiting = Stored(Now with { Revision = 1 });
        var finished = Stored(Now with { Revision = 1, Status = InstanceStatus.Finished }) with { Sent = [], Unsubscribe = true };

        Assert.True(CanShareCommit(waiting));
        Assert.True(CanShareCommit(finished));
        Assert.False(CanShareCommit(Stored()));
        Assert.False(CanShareCommit(FailedOnStart));
        Assert.False(CanShareCommit(waiting with { Sent = [Failing] }));
        Assert.False(CanShareCommit(waiting with { Sent = [Timer, Self("second", due: 200)] }));
        Assert.False(CanShareCommit(waiting with { Subscribed = [new("paid", Workflow, "wait")] }));
        Assert.False(CanShareCommit(finished with { Row = finished.Row! with { Status = InstanceStatus.Cancelled } }));

        static bool CanShareCommit(TurnCommit turn) => ((StoreInMemoryActor)turn.Command!).CanShareCommit(turn);
    }
}
