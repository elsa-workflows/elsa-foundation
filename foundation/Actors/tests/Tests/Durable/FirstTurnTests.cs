using Elsa.Actors.Durable;
using Elsa.Actors.Storage;
using Xunit;

namespace Elsa.Actors.Tests.Durable;

/// <summary>Which turns a store writes as the first turn of an actor, and which as a first turn that failed. It refuses any other turn.</summary>
public sealed class FirstTurnTests
{
    private const string Workflow = "0/order-1";
    private const string Parent = "0/basket-1";
    private static readonly Message Start = new("start", new(Workflow), Kinds.Start, Start: new("order", "order-v1", Parent: Parent, History: History.State));
    private static readonly FoundationHeaderChange Header = new("order-v1", new Dictionary<string, string>());
    private static readonly InstanceRow Started = new(Workflow, "order", "order-v1", InstanceStatus.Running, "{}", Revision: 1, Parent, History: History.State, Creation: 1)
        { NextJobGeneration = 0, FoundationDispatchHeader = new("tenant", "run-1", Header) };
    private static readonly Message Sent = new("sent", new(Workflow), "note");
    private static readonly Message Notice = new("notice", new(Parent), Kinds.ChildFinished);

    private static TurnCommit First(InstanceRow? row = null) =>
        new(Workflow, row ?? Started, null, [Start.InboxKey], [], [Sent], [], [], """["started"]""") { Header = Header, Command = new StartActor(Start) };

    private static TurnCommit Failed(InstanceRow? row = null) =>
        new(Workflow, (row ?? Started) with { Status = InstanceStatus.Faulted, Fault = "failed" }, null, [], [Start.InboxKey], [], [], [], """["parked"]""", Unsubscribe: true)
        {
            Header = Header, OpensPark = true, FoundationRootChildSends = [Notice],
            Command = new ParkActor([Start]) { Opens = true, Reason = ParkKeepReason.Consumed }
        };

    private static bool Covers(TurnCommit turn) => turn.Command switch
    {
        StartActor first => first.Covers(turn),
        ParkActor park => park.Covers(turn),
        _ => throw new InvalidOperationException()
    };

    [Fact]
    public void A_turn_that_takes_the_start_and_writes_the_actor_it_asks_for_is_covered()
    {
        Assert.True(Covers(First()));
        Assert.True(Covers(Failed()));
    }

    [Fact]
    public void A_turn_that_settles_another_message_than_the_start_is_not_covered()
    {
        Assert.False(Covers(First() with { Consumed = [] }));
        Assert.False(Covers(First() with { Consumed = [Start.InboxKey, new("other")] }));
        Assert.False(Covers(First() with { Done = [new("other")] }));
        Assert.False(Covers(Failed() with { Done = [new("other")] }));
    }

    public static TheoryData<string> OtherRows => [.. Changes.Keys];

    private static readonly Dictionary<string, Func<InstanceRow, InstanceRow>> Changes = new()
    {
        ["another actor"] = row => row with { Id = "0/order-2" },
        ["another model"] = row => row with { Model = "invoice" },
        ["another definition"] = row => row with { Definition = "order-v2" },
        ["another history"] = row => row with { History = History.Full },
        ["no parent"] = row => row with { Parent = null },
        ["a later revision"] = row => row with { Revision = 2 },
        ["suspended"] = row => row with { Suspended = true },
        ["no job generation"] = row => row with { NextJobGeneration = null },
        ["another header"] = row => row with { FoundationDispatchHeader = new("tenant", "run-1", Header with { TypeData = "other" }) }
    };

    [Theory, MemberData(nameof(OtherRows))]
    public void A_turn_that_writes_another_actor_than_the_start_asks_for_is_not_covered(string change)
    {
        Assert.False(Covers(First(Changes[change](Started))));
        Assert.False(Covers(Failed(Changes[change](Started))));
    }

    [Fact]
    public void A_turn_with_the_start_of_another_actor_is_not_covered()
    {
        var other = Start with { Target = new("0/order-2") };

        Assert.False(Covers(First() with { Command = new StartActor(other) }));
        Assert.False(Covers(Failed() with { Command = new ParkActor([other]) { Opens = true, Reason = ParkKeepReason.Consumed } }));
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

    [Fact]
    public void A_first_turn_that_fails_without_telling_the_parent_is_not_covered() =>
        Assert.False(Covers(Failed() with { FoundationRootChildSends = null }));
}
