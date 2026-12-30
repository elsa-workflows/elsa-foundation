using Elsa.Actors.Addressing;
using Elsa.Actors.Durable;
using Elsa.Actors.Inbox;
using Xunit;

namespace Elsa.Actors.Tests.Inbox;

public sealed class HeldDeliveriesTests
{
    private const string Workflow = "orders/1";
    private readonly HeldDeliveries _held = new();

    // ---- held by id ----

    [Fact]
    public void A_held_message_is_found_by_its_id_and_among_all()
    {
        var signal = Hold(Issued("paid", "signal"));
        var other = Hold(Issued("shipped", "signal"));

        Assert.Same(signal, _held.ById[signal.Message.InboxKey]);
        Assert.Same(other, _held.ById[other.Message.InboxKey]);
        AssertHolds(_held.All, signal, other);
    }

    [Fact]
    public void Holding_over_an_id_replaces_what_is_found_by_it_and_leaves_the_timed_jobs()
    {
        var ticket = TimedJob("charge");
        var replacement = new Delivery(ticket.Message, ticket.Seq) { Ticket = true, Key = ticket.Key };

        _held.Hold(replacement);

        AssertHolds(_held.All, replacement);
        AssertHolds(_held.TimedJobs, ticket);
    }

    [Fact]
    public void A_job_ticket_that_became_its_result_is_held_under_the_results_id_and_keeps_its_groups()
    {
        var ticket = TimedJob("charge");
        var from = ticket.Message.InboxKey;
        var result = Issued("charge/result", Kinds.JobFinished);
        ticket.Message = result;

        _held.Rekey(from, result.InboxKey, ticket);

        Assert.False(_held.ById.ContainsKey(from));
        Assert.Same(ticket, _held.ById[result.InboxKey]);
        AssertHolds(_held.All, ticket);
        AssertHolds(_held.TimedJobs, ticket);
    }

    [Fact]
    public void A_message_cannot_take_the_id_of_another_held_message()
    {
        var ticket = TimedJob("charge");
        var other = Hold(Issued("paid", "signal"));

        Assert.Throws<ArgumentException>(() => _held.Rekey(ticket.Message.InboxKey, other.Message.InboxKey, ticket));

        AssertHolds(_held.All, other);
        Assert.Same(other, _held.ById[other.Message.InboxKey]);
    }

    // ---- a message leaves ----

    [Fact]
    public void A_removed_job_ticket_is_no_longer_held_nor_timed()
    {
        var ticket = TimedJob("charge");
        var other = TimedJob("refund");

        _held.Remove(ticket);

        AssertHolds(_held.All, other);
        AssertHolds(_held.TimedJobs, other);
    }

    [Fact]
    public void A_removed_event_ticket_is_no_longer_held_nor_met_nor_exhausted()
    {
        var step = Hold(EventStep("read-1"));
        var other = Hold(EventStep("read-2"));
        foreach (var ticket in new[] { step, other })
        {
            _held.AddMeet(ticket);
            _held.AddExhaustedCatchUp(ticket);
        }

        _held.Remove(step);

        AssertHolds(_held.All, other);
        Assert.Equal([other], _held.Meets);
        AssertHolds(_held.ExhaustedCatchUps, other);
    }

    [Fact]
    public void A_message_is_removed_under_the_id_it_has_now()
    {
        var ticket = TimedJob("charge");
        var from = ticket.Message.InboxKey;
        var result = Issued("charge/result", Kinds.JobFinished);
        ticket.Message = result;
        _held.Rekey(from, result.InboxKey, ticket);

        _held.Remove(ticket);

        Assert.Empty(_held.All);
        Assert.Empty(_held.TimedJobs);
    }

    [Fact]
    public void Removing_a_message_stops_holding_the_one_that_was_held_over_its_id()
    {
        var ticket = TimedJob("charge");
        var replacement = new Delivery(ticket.Message, ticket.Seq) { Ticket = true, Key = ticket.Key };
        _held.Hold(replacement);

        _held.Remove(ticket);

        Assert.Empty(_held.All);
        Assert.Empty(_held.TimedJobs);
    }

    // ---- timed jobs ----

    [Fact]
    public void A_job_whose_deadline_was_seen_stays_held()
    {
        var ticket = TimedJob("charge");
        var other = TimedJob("refund");

        _held.RemoveTimedJob(ticket);

        AssertHolds(_held.TimedJobs, other);
        AssertHolds(_held.All, ticket, other);
    }

    // ---- joining a group ----

    [Fact]
    public void A_ticket_added_twice_to_the_timed_jobs_or_the_exhausted_tickets_is_there_once()
    {
        var job = TimedJob("charge");
        var step = Met(EventStep("read-1"));

        _held.AddTimedJob(job);
        _held.AddExhaustedCatchUp(step);
        _held.AddExhaustedCatchUp(step);

        Assert.Single(_held.TimedJobs);
        Assert.Single(_held.ExhaustedCatchUps);
    }

    // ---- event tickets ----

    [Fact]
    public void Event_tickets_are_kept_in_the_order_they_came()
    {
        var first = Met(EventStep("read-1"));
        var second = Met(Issued("meet-1", Kinds.Meet));
        var third = Met(EventStep("read-2"));

        Assert.Equal([first, second, third], _held.Meets);
        Assert.True(_held.AnyMeet(ticket => ticket == third));
        Assert.False(_held.AnyMeet(ticket => ticket.Taken));
    }

    [Fact]
    public void The_next_event_step_is_the_first_one_that_is_not_taken_and_goes_behind_the_others()
    {
        var taken = Met(EventStep("read-1"));
        taken.Taken = true;
        var meet = Met(Issued("meet-1", Kinds.Meet));
        var step = Met(EventStep("read-2"));
        var later = Met(EventStep("read-3"));

        Assert.Same(step, _held.RotateNextEventStep());

        Assert.Equal([taken, meet, later, step], _held.Meets);
        Assert.Same(later, _held.RotateNextEventStep());
        Assert.Equal([taken, meet, step, later], _held.Meets);
    }

    [Fact]
    public void Without_an_event_step_that_is_not_taken_there_is_no_next_one_and_the_order_stays()
    {
        var taken = Met(EventStep("read-1"));
        taken.Taken = true;
        var meet = Met(Issued("meet-1", Kinds.Meet));

        Assert.Null(_held.RotateNextEventStep());

        Assert.Equal([taken, meet], _held.Meets);
    }

    private Delivery Hold(Message message)
    {
        var item = new Delivery(message, seq: 1);
        _held.Hold(item);
        return item;
    }

    private Delivery Met(Message message)
    {
        var ticket = Hold(message);
        ticket.Ticket = true;
        _held.AddMeet(ticket);
        return ticket;
    }

    /// <summary>A message with an id of the engine's own, as a row of the inbox has it.</summary>
    private static Message Issued(string id, string kind) => new Message(id, new InstanceRef(Workflow), kind).AsIssued();

    /// <summary>A job's ticket with a deadline: held by id and among the timed jobs.</summary>
    private Delivery TimedJob(string key)
    {
        var ticket = Hold(Issued(key, Kinds.Job));
        (ticket.Ticket, ticket.Key, ticket.JobDeadline) = (true, key, 60_000);
        _held.AddTimedJob(ticket);
        return ticket;
    }

    private static void AssertHolds(IEnumerable<Delivery> actual, params Delivery[] expected) =>
        Assert.Equal(expected.ToHashSet(), actual.ToHashSet());

    /// <summary>A ticket for one fenced step of reading events for a parked workflow.</summary>
    private static Message EventStep(string id) => Issued(id, Kinds.Meet) with { ParkCatchUp = new("chain", 1, 1) };
}
