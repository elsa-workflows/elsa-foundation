using Elsa.Actors.Durable;
using Elsa.Actors.Storage;
using Xunit;

namespace Elsa.Actors.Tests.Durable;

/// <summary>Which turns record the result of a background job. A store writes no other turn with this command.</summary>
public sealed class RecordJobResultTests
{
    private const string Workflow = "0/order-1";
    private const long Deadline = 500;
    private static readonly JobRegistration Job = new("charge", 3);
    private static readonly InstanceRow Waiting = new(Workflow, "order", "order-v1", InstanceStatus.Running, "{}", Revision: 9, Parent: null, Fault: null, Creation: 1);
    private static readonly string Charged = Json.Write(new JobFinished("charge", "42", null));
    private static readonly string Timeout = Json.Write(new JobFinished("charge", null, "timeout"));
    private static readonly RecordJobResult TimedOut = new(Job, Deadline, completion: null, revision: 9);

    [Fact]
    public void A_result_in_the_place_of_the_ticket_and_the_deadline_is_covered() => Assert.True(TimedOut.Covers(Turn(TimedOut)));

    [Fact]
    public void A_turn_that_does_more_is_not_covered()
    {
        var turn = Turn(TimedOut);

        Assert.False(TimedOut.Covers(turn with { Consumed = [.. turn.Consumed, new("other")] }));
        Assert.False(TimedOut.Covers(turn with { Done = [new("other")] }));
        Assert.False(TimedOut.Covers(turn with { Sent = [.. turn.Sent, new("sent", new(Workflow), "note")] }));
        Assert.False(TimedOut.Covers(turn with { Held = [new("held")] }));
        Assert.False(TimedOut.Covers(turn with { Journal = """["entry"]""" }));
        Assert.False(TimedOut.Covers(turn with { FoundationRootPublications = [] }));
    }

    [Fact]
    public void The_result_of_another_job_is_not_covered() =>
        Assert.False(TimedOut.Covers(Turn(TimedOut) with { Sent = [Result(Job with { Generation = 4 }, Timeout)] }));

    [Fact]
    public void A_job_without_a_completion_can_only_time_out() =>
        Assert.False(TimedOut.Covers(Turn(TimedOut) with { Sent = [Result(Job, Charged)] }));

    [Theory]
    [InlineData(Deadline - 1, true)]
    [InlineData(Deadline, false)]
    public void A_job_that_ended_at_its_deadline_or_later_has_no_result(long endedAt, bool covered)
    {
        var message = new Message("job", new(Workflow), Kinds.Job);
        var command = new RecordJobResult(Job, Deadline, new(message, message with { Kind = Kinds.JobFinished, Payload = Charged }, endedAt), revision: 9);

        Assert.Equal(covered, command.Covers(Turn(command)));
    }

    private static TurnCommit Turn(RecordJobResult command) =>
        new(Workflow, Waiting, 9, [new("deadline"), new("ticket")], [], [Result(Job, command.Completion is null ? Timeout : Charged)], [], [], null) { Command = command };

    private static Message Result(JobRegistration job, string payload) => RootJobTicket.RecordedResult(Workflow, job.Key, job.Generation, payload);
}
