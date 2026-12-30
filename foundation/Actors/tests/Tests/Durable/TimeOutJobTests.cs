using Elsa.Actors.Durable;
using Elsa.Actors.Storage;
using Xunit;

namespace Elsa.Actors.Tests.Durable;

/// <summary>Which turns end a background job whose deadline has passed. A store writes no other turn with this command.</summary>
public sealed class TimeOutJobTests
{
    private const string Workflow = "0/order-1";
    private static readonly JobRegistration Job = new("charge", 3);
    private static readonly InstanceRow Waiting = new(Workflow, "order", "order-v1", InstanceStatus.Running, "{}", Revision: 10, Parent: null, Fault: null, Creation: 1);
    private static readonly TimeOutJob Command = new(Job, deadline: 500, revision: 9);
    private static readonly TurnCommit Turn =
        new(Workflow, Waiting, 9, [new("deadline"), new("ticket")], [], [RootJobTicket.TimedOut(Workflow, Job)], [], [], null) { Command = Command };

    [Fact]
    public void A_result_in_the_place_of_the_ticket_and_the_deadline_is_covered() => Assert.True(Command.Covers(Turn));

    [Fact]
    public void A_turn_that_does_more_is_not_covered()
    {
        Assert.False(Command.Covers(Turn with { Consumed = [.. Turn.Consumed, new("other")] }));
        Assert.False(Command.Covers(Turn with { Done = [new("other")] }));
        Assert.False(Command.Covers(Turn with { Sent = [.. Turn.Sent, new("sent", new(Workflow), "note")] }));
        Assert.False(Command.Covers(Turn with { Held = [new("held")] }));
        Assert.False(Command.Covers(Turn with { Journal = """["entry"]""" }));
        Assert.False(Command.Covers(Turn with { FoundationRootPublications = [] }));
    }

    [Fact]
    public void The_result_of_another_job_is_not_covered() =>
        Assert.False(Command.Covers(Turn with { Sent = [RootJobTicket.TimedOut(Workflow, Job with { Generation = 4 })] }));

    [Fact]
    public void Any_other_result_than_the_timeout_is_not_covered() =>
        Assert.False(Command.Covers(Turn with { Sent = [RootJobTicket.RecordedResult(Workflow, Job.Key, Job.Generation, "{}")] }));
}
