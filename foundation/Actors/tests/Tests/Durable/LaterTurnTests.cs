using Elsa.Actors.Admissions;
using Elsa.Actors.Durable;
using Elsa.Actors.Storage;
using Xunit;

namespace Elsa.Actors.Tests.Durable;

/// <summary>Which turns a store writes as a later turn of an actor, and which as an operator's command on it. It refuses any other turn.</summary>
public sealed class LaterTurnTests
{
    private const string Workflow = "0/order-1";
    private static readonly InstanceRow Running = new(Workflow, "order", "order-v1", InstanceStatus.Running, "{}", Revision: 10, Parent: null, Creation: 1);
    private static readonly Message Paid = new("paid", new(Workflow), "paid");
    private static readonly Message Sent = new("sent", new(Workflow), "note");

    private static TurnCommit Continue(params Message[] inputs) =>
        new(Workflow, Running, 9, [.. inputs.Select(input => input.InboxKey)], [], [Sent], [], [], """["paid"]""") { Command = new ContinueActor(inputs) };

    private static TurnCommit Apply(string kind, InstanceRow after)
    {
        var asked = new Message("asked", new(Workflow), kind) { Operator = new(Selection: null) };
        return new(Workflow, after, 9, [], [asked.InboxKey], [], [], [], kind == Kinds.Terminate ? """["ended"]""" : null,
            Unsubscribe: after.Status != InstanceStatus.Running) { Command = new ApplyOperatorCommand(asked, 9) };
    }

    private static bool Covers(TurnCommit turn) => turn.Command switch
    {
        ContinueActor next => next.Covers(turn),
        ApplyOperatorCommand apply => apply.Covers(turn),
        _ => throw new InvalidOperationException()
    };

    [Fact]
    public void A_turn_with_the_messages_of_its_command_is_covered()
    {
        Assert.True(Covers(Continue(Paid)));
        Assert.True(Covers(Continue(Paid, new("shipped", new(Workflow), "shipped"))));
    }

    [Fact]
    public void A_turn_that_settles_other_messages_than_those_of_its_command_is_not_covered()
    {
        Assert.False(Covers(Continue()));
        Assert.False(Covers(Continue(Paid) with { Consumed = [] }));
        Assert.False(Covers(Continue(Paid) with { Done = [new("other")] }));
    }

    [Fact]
    public void The_result_of_a_job_is_only_covered_when_the_turn_takes_nothing_else()
    {
        var result = RootJobTicket.RecordedResult(Workflow, "charge", 3, "{}");

        Assert.True(Covers(Continue(result)));
        Assert.False(Covers(Continue(result, Paid)));
    }

    [Fact]
    public void A_turn_ends_only_the_job_whose_result_it_takes()
    {
        var result = RootJobTicket.RecordedResult(Workflow, "charge", 3, JobResultEncoding.Payload(new("charge", "{}", null)));

        Assert.True(Covers(Ends(result, "charge", 3)));
        Assert.False(Covers(Ends(result, "charge", 2)));
        Assert.False(Covers(Ends(result, "ship", 3)));
        Assert.False(Covers(Ends(Paid, "charge", 3)));

        static TurnCommit Ends(Message input, string key, long generation) => Continue(input) with
        {
            Command = new ContinueActor([input])
            {
                EndsJob = new(new("tenant", 0, Workflow, 1, key, generation), new("tenant", 0, Workflow, 1), "worker", "attempt", Slot: 1, AttemptNumber: 1, 0, 0)
            }
        };
    }

    [Fact]
    public void A_turn_with_an_effect_that_a_store_does_not_write_is_not_covered()
    {
        Assert.False(Covers(Continue(Paid) with { Held = [new("held")] }));
        Assert.False(Covers(Continue(Paid) with { OpensPark = true }));
        Assert.False(Covers(Continue(Paid) with { Delete = true }));
        Assert.False(Covers(Continue(Paid) with { Row = Running with { Fault = "failed" } }));
        Assert.False(Covers(Continue(Paid) with { Row = Running with { Retired = true } }));
    }

    [Fact]
    public void A_turn_that_skips_a_revision_is_not_covered() => Assert.False(Covers(Continue(Paid) with { Expected = 8 }));

    [Fact]
    public void The_first_turn_of_an_actor_is_not_covered() =>
        Assert.False(Covers(Continue(Paid) with { Row = Running with { Revision = 1 }, Expected = null }));

    [Fact]
    public void A_turn_that_writes_another_actor_is_not_covered() =>
        Assert.False(Covers(Continue(Paid) with { Row = Running with { Id = "0/order-2" } }));

    [Fact]
    public void An_actor_gives_up_its_waits_when_it_ends_and_only_then()
    {
        var ended = Continue(Paid) with { Row = Running with { Status = InstanceStatus.Finished } };

        Assert.False(Covers(ended));
        Assert.True(Covers(ended with { Unsubscribe = true }));
        Assert.False(Covers(Continue(Paid) with { Unsubscribe = true }));
    }

    [Fact]
    public void An_operators_command_is_not_covered_as_a_turn_of_the_actors_own()
    {
        var asked = new Message("asked", new(Workflow), Kinds.Suspend) { Operator = new(Selection: null) };

        Assert.False(Covers(Continue(asked)));
    }

    [Fact]
    public void An_operators_command_is_covered_when_the_actor_is_what_the_command_makes_of_it()
    {
        var suspended = Running with { Suspended = true };
        var cancelled = Running with { Status = InstanceStatus.Cancelled };

        Assert.True(Covers(Apply(Kinds.Suspend, suspended)));
        Assert.True(Covers(Apply(Kinds.Resume, Running)));
        Assert.True(Covers(Apply(Kinds.Terminate, cancelled)));
        Assert.False(Covers(Apply(Kinds.Suspend, Running)));
        Assert.False(Covers(Apply(Kinds.Resume, suspended)));
        Assert.False(Covers(Apply(Kinds.Terminate, Running with { Status = InstanceStatus.Finished })));
        Assert.False(Covers(Apply(Kinds.Recover, Running)));
    }

    [Fact]
    public void An_operators_command_is_not_covered_at_another_revision_than_the_one_it_was_decided_at()
    {
        var suspend = Apply(Kinds.Suspend, Running with { Suspended = true });

        Assert.False(Covers(suspend with { Command = new ApplyOperatorCommand(suspend.Command!.Operator!, 8) }));
    }

    [Fact]
    public void An_operators_command_can_withdraw_waits_of_the_actor() =>
        Assert.True(Covers(Apply(Kinds.Suspend, Running with { Suspended = true }) with { Unsubscribed = [new("order.paid", Workflow, "wait-1")] }));

    [Fact]
    public void An_operators_command_that_sends_something_or_leaves_out_its_history_is_not_covered()
    {
        var ended = Apply(Kinds.Terminate, Running with { Status = InstanceStatus.Cancelled });

        Assert.False(Covers(ended with { Sent = [Sent] }));
        Assert.False(Covers(ended with { Journal = null }));
    }
}
