using Elsa.Actors.Inbox;
using Elsa.Actors.Partitions;
using Elsa.Actors.Storage;
using Xunit;

namespace Elsa.Actors.Tests.Inbox;

public sealed class PollProgressTests
{
    private static readonly InboxKey Message = new("m1");
    private static readonly InboxKey Other = new("m2");
    private readonly PollProgress _poll = new(Flaw.None);

    // ---- a message is held at most once (F5) ----

    [Fact]
    public void A_message_consumed_while_a_poll_is_in_flight_is_outdated_in_that_poll()
    {
        _poll.Begin();
        _poll.NoteOutdated(Message);
        _poll.End();

        Assert.True(_poll.IsOutdated(Message));
        Assert.False(_poll.IsOutdated(Other));
    }

    [Fact]
    public void A_message_consumed_after_the_poll_ended_is_not_outdated_in_that_poll()
    {
        _poll.Begin();
        _poll.End();

        _poll.NoteOutdated(Message);

        Assert.False(_poll.IsOutdated(Message));
    }

    [Fact]
    public void A_workflow_whose_rows_a_commit_changed_during_a_poll_has_outdated_rows_in_that_poll()
    {
        _poll.Begin();
        _poll.NoteOutdatedRowsOf("order-1");
        _poll.End();

        Assert.True(_poll.HasOutdatedRowsOf("order-1"));
        Assert.False(_poll.HasOutdatedRowsOf("order-2"));
    }

    [Fact]
    public void A_commit_after_the_poll_ended_does_not_outdate_the_rows_of_that_poll()
    {
        _poll.Begin();
        _poll.End();

        _poll.NoteOutdatedRowsOf("order-1");

        Assert.False(_poll.HasOutdatedRowsOf("order-1"));
    }

    [Fact]
    public void Nothing_is_noted_before_the_first_poll()
    {
        _poll.NoteOutdated(Message);
        _poll.NoteOutdatedRowsOf("order-1");

        Assert.False(_poll.IsOutdated(Message));
        Assert.False(_poll.HasOutdatedRowsOf("order-1"));
    }

    [Fact]
    public void The_next_poll_begins_without_the_notes_of_the_poll_before_it()
    {
        _poll.Begin();
        _poll.NoteOutdated(Message);
        _poll.NoteOutdatedRowsOf("order-1");
        _poll.End();

        _poll.Begin();

        Assert.False(_poll.IsOutdated(Message));
        Assert.False(_poll.HasOutdatedRowsOf("order-1"));
    }

    [Fact]
    public void A_poll_is_in_flight_from_its_begin_to_its_end()
    {
        Assert.False(_poll.InFlight);
        _poll.Begin();
        Assert.True(_poll.InFlight);
        _poll.End();
        Assert.False(_poll.InFlight);
    }

    // ---- catching up (F1) ----

    [Fact]
    public void An_owner_starts_behind()
    {
        Assert.False(_poll.CaughtUp);
    }

    [Fact]
    public void An_owner_that_caught_up_stays_so_over_the_next_poll_until_it_falls_behind()
    {
        _poll.CatchUp();
        _poll.Begin();
        _poll.End();
        Assert.True(_poll.CaughtUp);

        _poll.FallBehind();
        Assert.False(_poll.CaughtUp);
    }

    [Fact]
    public void A_poll_short_of_its_limit_left_nothing_unread()
    {
        Assert.True(_poll.LeftNothingUnread(rows: 99, limit: 100));
    }

    [Fact]
    public void A_poll_that_filled_its_limit_may_have_left_rows_unread()
    {
        Assert.False(_poll.LeftNothingUnread(rows: 100, limit: 100));
    }

    [Fact]
    public void A_short_poll_left_a_row_unread_while_a_row_the_owner_expects_has_not_come_back()
    {
        _poll.Expect(Message, partition: 3);
        _poll.Expect(Other, partition: 3);
        _poll.StopExpecting(Message);

        Assert.False(_poll.LeftNothingUnread(rows: 0, limit: 100));

        _poll.StopExpecting(Other);

        Assert.True(_poll.LeftNothingUnread(rows: 0, limit: 100));
    }

    [Fact]
    public void A_row_stays_expected_over_a_poll_that_did_not_bring_it()
    {
        _poll.Expect(Message, partition: 3);

        _poll.Begin();
        _poll.End();

        Assert.False(_poll.LeftNothingUnread(rows: 0, limit: 100));
    }

    [Fact]
    public void A_row_expected_twice_comes_back_once()
    {
        _poll.Expect(Message, partition: 3);
        _poll.Expect(Message, partition: 3);
        _poll.StopExpecting(Message);

        Assert.True(_poll.LeftNothingUnread(rows: 0, limit: 100));
    }

    [Fact]
    public void Rows_in_partitions_the_owner_gave_up_are_not_expected_any_more()
    {
        _poll.Expect(Message, partition: 3);
        _poll.Expect(Other, partition: 4);

        _poll.StopExpectingFrom(new HashSet<int> { 3 });
        Assert.False(_poll.LeftNothingUnread(rows: 0, limit: 100));     // the row in partition 4 is still out

        _poll.StopExpectingFrom(new HashSet<int> { 4 });
        Assert.True(_poll.LeftNothingUnread(rows: 0, limit: 100));
    }

    // ---- the mutation the simulation must catch ----

    [Fact]
    public void Another_mutation_does_not_stop_the_notes()
    {
        var poll = new PollProgress(~Flaw.PollRace);

        poll.Begin();
        poll.NoteOutdated(Message);
        poll.NoteOutdatedRowsOf("order-1");

        Assert.True(poll.IsOutdated(Message));
        Assert.True(poll.HasOutdatedRowsOf("order-1"));
    }

    [Fact]
    public void With_the_poll_race_mutation_nothing_is_noted_during_a_poll_and_the_rest_works_as_without_it()
    {
        var poll = new PollProgress(Flaw.PollRace);

        poll.Begin();
        poll.NoteOutdated(Message);
        poll.NoteOutdatedRowsOf("order-1");
        poll.Expect(Other, partition: 3);

        Assert.True(poll.InFlight);
        Assert.False(poll.IsOutdated(Message));
        Assert.False(poll.HasOutdatedRowsOf("order-1"));
        Assert.False(poll.LeftNothingUnread(rows: 0, limit: 100));
    }
}
