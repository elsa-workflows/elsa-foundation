using Elsa.Actors.Durable;
using Elsa.Actors.Storage;
using Xunit;

namespace Elsa.Actors.Tests.Durable;

/// <summary>Which turns a store writes as the first turn of an actor. It refuses any other turn.</summary>
public sealed class FirstTurnTests
{
    private const string Workflow = "0/order-1";
    private static readonly Message Start = new("start", new(Workflow), Kinds.Start, Start: new("order", "order-v1", Parent: "0/basket-1"));
    private static readonly InstanceRow Started = new(Workflow, "order", "order-v1", InstanceStatus.Running, "{}", Revision: 1, Parent: "0/basket-1", Creation: 1);
    private static readonly Message Sent = new("sent", new(Workflow), "note");

    private static TurnCommit First(InstanceRow? row = null) =>
        new(Workflow, row ?? Started, null, [Start.InboxKey], [], [Sent], [], [], """["started"]""") { Command = new StartActor(Start) };

    private static bool Covers(TurnCommit turn) => ((StartActor)turn.Command!).Covers(turn);

    [Fact]
    public void A_turn_that_takes_the_start_and_writes_the_actor_it_asks_for_is_covered() => Assert.True(Covers(First()));

    [Fact]
    public void A_turn_that_settles_another_message_than_the_start_is_not_covered()
    {
        Assert.False(Covers(First() with { Consumed = [] }));
        Assert.False(Covers(First() with { Consumed = [Start.InboxKey, new("other")] }));
        Assert.False(Covers(First() with { Done = [new("other")] }));
    }

    [Fact]
    public void A_turn_that_writes_another_actor_than_the_start_asks_for_is_not_covered()
    {
        Assert.False(Covers(First(Started with { Id = "0/order-2" })));
        Assert.False(Covers(First(Started with { Model = "invoice" })));
        Assert.False(Covers(First(Started with { Definition = "order-v2" })));
        Assert.False(Covers(First(Started with { Parent = null })));
    }

    [Fact]
    public void A_turn_of_an_actor_that_is_stored_already_is_not_covered() =>
        Assert.False(Covers(First(Started with { Revision = 2 }) with { Expected = 1 }));

    [Fact]
    public void A_first_turn_without_its_history_is_not_covered() => Assert.False(Covers(First() with { Journal = null }));

    [Fact]
    public void An_actor_that_ends_in_its_first_turn_is_covered_when_it_leaves_nothing_behind()
    {
        var ended = First(Started with { Status = InstanceStatus.Finished }) with { Unsubscribe = true, Sent = [] };

        Assert.True(Covers(ended));
        Assert.False(Covers(ended with { Sent = [Sent] }));
        Assert.False(Covers(ended with { Row = ended.Row! with { Jobs = "charge" } }));
    }
}
