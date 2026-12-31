using Elsa.Actors.Addressing;
using Elsa.Actors.Durable;
using Elsa.Actors.Inbox;
using Elsa.Actors.Jobs;
using Xunit;

namespace Elsa.Actors.Tests.Jobs;

public sealed class JobHandoverTests
{
    private const string Workflow = "orders/1";
    private const long Deadline = 60_000;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Briefly = TimeSpan.FromMilliseconds(200);

    private readonly HeldDeliveries _held = new();
    private readonly Slot _slot = new();
    private readonly JobHandover _handover;
    private long _now = 1_000;
    private long _observed = 40;

    public JobHandoverTests() => _handover = new(() => _now, () => ++_observed);

    // ---- publishing and receiving ----

    [Fact]
    public void A_published_result_waits_for_the_Worker_with_its_time_and_the_next_observation_number()
    {
        var ticket = Job("charge");
        using var attempt = new CancellationTokenSource();
        var result = Result(ticket);

        Assert.True(_handover.IsEmpty);
        Assert.True(_handover.Publish(ticket, _slot, attempt.Token, result, deadline: null));

        Assert.False(_handover.IsEmpty);
        Assert.True(_handover.TryReceive(out var received));
        Assert.Equal(new JobPublication(ticket, _slot, attempt.Token, result, At: 1_000, Order: 41), received);
        Assert.True(_handover.IsEmpty);
        Assert.False(_handover.TryReceive(out _));
    }

    [Fact]
    public void Outcomes_are_received_in_the_order_they_were_published()
    {
        var charge = Job("charge");
        var ship = Job("ship");
        _handover.Publish(charge, _slot, default, Result(charge), deadline: null);
        _now = 1_200;
        _handover.Publish(ship, _slot, default, Result(ship), deadline: null);

        Assert.True(_handover.TryReceive(out var first));
        Assert.True(_handover.TryReceive(out var second));
        Assert.Equal((charge, 1_000, 41), (first.Ticket, first.At, first.Order));
        Assert.Equal((ship, 1_200, 42), (second.Ticket, second.At, second.Order));
    }

    [Fact]
    public void An_outcome_without_a_result_waits_for_the_Worker_like_a_result()
    {
        var ticket = Job("charge");

        Assert.True(_handover.Publish(ticket, _slot, default, result: null, deadline: null));

        Assert.True(_handover.TryReceive(out var received));
        Assert.Equal(new JobPublication(ticket, _slot, default, Result: null, At: 1_000, Order: 41), received);
    }

    [Fact]
    public void A_scheduler_refusal_waits_for_the_Worker_without_a_time_and_takes_no_observation_number()
    {
        var ticket = Job("charge");
        using var attempt = new CancellationTokenSource();

        _handover.PublishSchedulerRefusal(ticket, _slot, attempt.Token);

        Assert.True(_handover.TryReceive(out var received));
        Assert.Equal(new JobPublication(ticket, _slot, attempt.Token, Result: null, At: 0, Order: 0, SchedulerRejected: true), received);
        Assert.Equal(40, _observed);
    }

    // ---- a result against the job's deadline ----

    [Fact]
    public void A_result_just_before_the_jobs_deadline_is_accepted()
    {
        var ticket = TimedJob("charge");
        _now = Deadline - 1;

        Assert.True(_handover.Publish(ticket, _slot, default, Result(ticket), ticket.JobDeadline));

        Assert.False(_handover.IsEmpty);
    }

    [Fact]
    public void A_result_at_the_jobs_deadline_is_refused_and_takes_no_observation_number()
    {
        var ticket = TimedJob("charge");
        _now = Deadline;

        Assert.False(_handover.Publish(ticket, _slot, default, Result(ticket), ticket.JobDeadline));

        Assert.True(_handover.IsEmpty);
        Assert.Equal(40, _observed);
    }

    [Fact]
    public void An_outcome_of_a_job_whose_deadline_has_closed_is_refused()
    {
        var ticket = TimedJob("charge");
        _now = Deadline;
        _handover.CloseDueDeadlines(_held);
        // With a clock that does not go back, the deadline itself refuses this outcome as well. The test turns the
        // clock back to show that the closed mark alone refuses it.
        _now = Deadline - 1;

        Assert.False(_handover.Publish(ticket, _slot, default, Result(ticket), ticket.JobDeadline));

        Assert.True(_handover.IsEmpty);
        Assert.Equal(40, _observed);
    }

    [Fact]
    public void An_outcome_of_a_job_that_is_being_withdrawn_is_refused()
    {
        var ticket = Job("charge");
        _handover.TryBeginWithdrawal(ticket);

        Assert.False(_handover.Publish(ticket, _slot, default, Result(ticket), deadline: null));
        Assert.False(_handover.Publish(ticket, _slot, default, result: null, deadline: null));

        Assert.True(_handover.IsEmpty);
        Assert.Equal(40, _observed);
    }

    [Fact]
    public void An_outcome_is_accepted_again_once_the_Worker_has_cleared_the_withdrawal_mark()
    {
        var ticket = Job("charge");
        _handover.TryBeginWithdrawal(ticket);
        ticket.WithdrawingJob = false; // Worker.CommitAsync, once the store has taken the trial back

        Assert.True(_handover.Publish(ticket, _slot, default, Result(ticket), deadline: null));
    }

    /// <summary>A scheduler's refusal for a job that is being withdrawn has no known path in the Worker.</summary>
    [Fact]
    public void A_scheduler_refusal_is_accepted_for_a_job_that_is_being_withdrawn()
    {
        var ticket = Job("charge");
        _handover.TryBeginWithdrawal(ticket);

        _handover.PublishSchedulerRefusal(ticket, _slot, default);

        Assert.True(_handover.TryReceive(out var received));
        Assert.True(received.SchedulerRejected);
    }

    // ---- withdrawing a job ----

    [Fact]
    public void Withdrawing_a_job_marks_its_ticket_once()
    {
        var ticket = Job("charge");

        Assert.True(_handover.TryBeginWithdrawal(ticket));
        Assert.True(ticket.WithdrawingJob);
        Assert.False(_handover.TryBeginWithdrawal(ticket));
        Assert.True(ticket.WithdrawingJob);
    }

    [Fact]
    public void A_job_whose_result_waits_for_the_Worker_is_not_withdrawn()
    {
        var ticket = Job("charge");
        _handover.Publish(ticket, _slot, default, Result(ticket), deadline: null);

        Assert.False(_handover.TryBeginWithdrawal(ticket));

        Assert.False(ticket.WithdrawingJob);
        Assert.True(_handover.TryReceive(out var received));
        Assert.Same(ticket, received.Ticket);
    }

    /// <summary>The Worker drops a result it receives for an attempt that is no longer the ticket's: the ticket stays a ticket.</summary>
    [Fact]
    public void A_result_that_the_Worker_has_received_no_longer_keeps_the_job_from_being_withdrawn()
    {
        var ticket = Job("charge");
        _handover.Publish(ticket, _slot, default, Result(ticket), deadline: null);
        _handover.TryReceive(out _);

        Assert.True(_handover.TryBeginWithdrawal(ticket));
    }

    [Fact]
    public void The_waiting_result_of_another_job_does_not_keep_a_job_from_being_withdrawn()
    {
        var charge = Job("charge");
        var ship = Job("ship");
        _handover.Publish(ship, _slot, default, Result(ship), deadline: null);

        Assert.True(_handover.TryBeginWithdrawal(charge));

        Assert.True(charge.WithdrawingJob);
        Assert.False(ship.WithdrawingJob);
    }

    [Fact]
    public void A_job_that_published_only_that_it_never_began_can_be_withdrawn()
    {
        var ticket = Job("charge");
        _handover.Publish(ticket, _slot, default, result: null, deadline: null);

        Assert.True(_handover.TryBeginWithdrawal(ticket));
        Assert.True(ticket.WithdrawingJob);
    }

    [Fact]
    public void A_job_whose_deadline_has_closed_is_not_withdrawn()
    {
        var ticket = TimedJob("charge");
        _now = Deadline;
        _handover.CloseDueDeadlines(_held);

        Assert.False(_handover.TryBeginWithdrawal(ticket));
        Assert.False(ticket.WithdrawingJob);
    }

    // ---- closing deadlines ----

    [Fact]
    public void A_deadline_that_the_clock_has_reached_closes_and_the_job_stops_being_timed()
    {
        var ticket = TimedJob("charge");
        _now = Deadline;

        var (cutoff, closed, resultWaits) = _handover.CloseDueDeadlines(_held);

        Assert.Equal(Deadline, cutoff);
        Assert.Equal([ticket], closed);
        Assert.False(resultWaits);
        Assert.True(ticket.JobDeadlineClosed);
        Assert.Empty(_held.TimedJobs);
    }

    [Fact]
    public void A_deadline_that_the_clock_has_not_reached_stays_open_and_the_job_stays_timed()
    {
        var ticket = TimedJob("charge");
        _now = Deadline - 1;

        var (cutoff, closed, resultWaits) = _handover.CloseDueDeadlines(_held);

        Assert.Equal(Deadline - 1, cutoff);
        Assert.Empty(closed);
        Assert.False(resultWaits);
        Assert.False(ticket.JobDeadlineClosed);
        Assert.Equal([ticket], _held.TimedJobs);
    }

    [Fact]
    public void All_deadlines_are_checked_against_one_reading_of_the_clock()
    {
        var charge = TimedJob("charge");
        var ship = TimedJob("ship");
        ship.JobDeadline = Deadline + 1;
        var readings = Deadline;
        var handover = new JobHandover(() => readings++, () => ++_observed);

        var (cutoff, closed, _) = handover.CloseDueDeadlines(_held);

        Assert.Equal(Deadline + 1, readings);
        Assert.Equal(Deadline, cutoff);
        Assert.Equal([charge], closed);
        Assert.False(ship.JobDeadlineClosed);
        Assert.Equal([ship], _held.TimedJobs);
    }

    [Fact]
    public void A_due_job_that_is_being_withdrawn_stays_timed_and_its_deadline_stays_open()
    {
        var ticket = TimedJob("charge");
        _handover.TryBeginWithdrawal(ticket);
        _now = Deadline;

        var (_, closed, resultWaits) = _handover.CloseDueDeadlines(_held);

        Assert.Empty(closed);
        Assert.False(resultWaits);
        Assert.False(ticket.JobDeadlineClosed);
        Assert.Equal([ticket], _held.TimedJobs);
    }

    [Fact]
    public void A_due_job_whose_result_waits_for_the_Worker_stops_being_timed_and_keeps_its_deadline_open()
    {
        var ticket = TimedJob("charge");
        _now = Deadline - 1;
        _handover.Publish(ticket, _slot, default, Result(ticket), ticket.JobDeadline);
        _now = Deadline;

        var (_, closed, resultWaits) = _handover.CloseDueDeadlines(_held);

        Assert.Empty(closed);
        Assert.True(resultWaits);
        Assert.False(ticket.JobDeadlineClosed);
        Assert.Empty(_held.TimedJobs);
        Assert.False(_handover.IsEmpty);
    }

    [Fact]
    public void The_waiting_result_of_another_job_does_not_keep_a_due_deadline_open()
    {
        var charge = TimedJob("charge");
        var ship = Job("ship");
        _handover.Publish(ship, _slot, default, Result(ship), deadline: null);
        _now = Deadline;

        var (_, closed, resultWaits) = _handover.CloseDueDeadlines(_held);

        Assert.Equal([charge], closed);
        Assert.False(resultWaits);
    }

    /// <summary>The Worker drops a result it receives for an attempt that is no longer the ticket's: the ticket stays a ticket.</summary>
    [Fact]
    public void A_result_that_the_Worker_has_received_no_longer_keeps_a_due_deadline_open()
    {
        var ticket = TimedJob("charge");
        _handover.Publish(ticket, _slot, default, Result(ticket), ticket.JobDeadline);
        _handover.TryReceive(out _);
        _now = Deadline;

        var (_, closed, resultWaits) = _handover.CloseDueDeadlines(_held);

        Assert.Equal([ticket], closed);
        Assert.False(resultWaits);
    }

    [Fact]
    public void A_waiting_result_keeps_only_its_own_jobs_deadline_open_among_the_due_jobs()
    {
        var charge = TimedJob("charge");
        var ship = TimedJob("ship");
        var bill = TimedJob("bill");
        _now = Deadline - 1;
        _handover.Publish(ship, _slot, default, Result(ship), ship.JobDeadline);
        _now = Deadline;

        var (_, closed, resultWaits) = _handover.CloseDueDeadlines(_held);

        Assert.Equal([charge, bill], closed.OrderByDescending(ticket => ticket.Key));
        Assert.True(resultWaits);
        Assert.False(ship.JobDeadlineClosed);
        Assert.Empty(_held.TimedJobs);
    }

    [Fact]
    public void A_due_job_that_published_only_that_it_never_began_has_its_deadline_closed()
    {
        var ticket = TimedJob("charge");
        _now = Deadline - 1;
        _handover.Publish(ticket, _slot, default, result: null, ticket.JobDeadline);
        _now = Deadline;

        var (_, closed, resultWaits) = _handover.CloseDueDeadlines(_held);

        Assert.Equal([ticket], closed);
        Assert.False(resultWaits);
        Assert.True(ticket.JobDeadlineClosed);
    }

    [Fact]
    public void A_due_job_that_has_completed_stops_being_timed_without_closing_its_deadline()
    {
        // The pass received the result: the ticket became its result (Worker.ReceiveJobPublications).
        var ticket = TimedJob("charge");
        (ticket.CompletedJob, ticket.Original, ticket.Message, ticket.Ticket) = (true, ticket.Message, Result(ticket), false);
        _now = Deadline;

        var (_, closed, resultWaits) = _handover.CloseDueDeadlines(_held);

        Assert.Empty(closed);
        Assert.False(resultWaits);
        Assert.False(ticket.JobDeadlineClosed);
        Assert.Empty(_held.TimedJobs);
    }

    [Fact]
    public void A_due_job_that_a_turn_or_a_commit_has_taken_stops_being_timed_without_closing_its_deadline()
    {
        var ticket = TimedJob("charge");
        ticket.Taken = true;
        _now = Deadline;

        var (_, closed, resultWaits) = _handover.CloseDueDeadlines(_held);

        Assert.Empty(closed);
        Assert.False(resultWaits);
        Assert.False(ticket.JobDeadlineClosed);
        Assert.Empty(_held.TimedJobs);
    }

    // ---- one order for a result, a deadline and a withdrawal ----
    //
    // In each test a second caller starts on another thread while a job is inside Publish: once at the job's reading
    // of the clock, and once when the job has taken its number. The tests show that the second caller does not get
    // in at those two points. They do not hold the job between its number and the queue, so they do not show that
    // step. With the lock in place they fail only when a thread of the pool does not get to run for the whole of
    // Patience. Without the lock they fail, unless the second caller, already running, does not get through one
    // short call within Briefly.

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_withdrawal_that_begins_while_a_result_is_published_waits_and_then_finds_the_result(bool afterTheNumberWasTaken)
    {
        var ticket = Job("charge");
        var (handover, withdrawal) = Raced(afterTheNumberWasTaken, racer => racer.TryBeginWithdrawal(ticket));

        Assert.True(handover.Publish(ticket, _slot, default, Result(ticket), deadline: null));

        Assert.False(await withdrawal().WaitAsync(Patience));
        Assert.False(ticket.WithdrawingJob);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_deadline_check_that_begins_while_a_result_is_published_waits_and_then_finds_the_result(bool afterTheNumberWasTaken)
    {
        var ticket = TimedJob("charge");
        _now = Deadline - 1;
        var (handover, check) = Raced(afterTheNumberWasTaken, racer => racer.CloseDueDeadlines(_held), racersTime: Deadline);

        Assert.True(handover.Publish(ticket, _slot, default, Result(ticket), ticket.JobDeadline));

        var (cutoff, closed, resultWaits) = await check().WaitAsync(Patience);
        Assert.Equal(Deadline, cutoff);
        Assert.Empty(closed);
        Assert.True(resultWaits);
        Assert.False(ticket.JobDeadlineClosed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Two_jobs_that_publish_at_the_same_moment_wait_in_the_order_of_their_numbers(bool afterTheNumberWasTaken)
    {
        var charge = Job("charge");
        var ship = Job("ship");
        var (handover, second) = Raced(afterTheNumberWasTaken, racer => racer.Publish(ship, _slot, default, Result(ship), deadline: null));

        Assert.True(handover.Publish(charge, _slot, default, Result(charge), deadline: null));

        Assert.True(await second().WaitAsync(Patience));
        Assert.True(handover.TryReceive(out var first));
        Assert.True(handover.TryReceive(out var next));
        Assert.Equal((charge, 41), (first.Ticket, first.Order));
        Assert.Equal((ship, 42), (next.Ticket, next.Order));
    }

    /// <summary>
    /// A handover whose first caller is raced: at its reading of the clock, or when it takes its number, the test
    /// starts <paramref name="racer"/> on another thread, waits until it runs, and gives it a short time in which it
    /// must not finish. The racer reads <paramref name="racersTime"/> from the clock when one is given.
    /// </summary>
    private (JobHandover Handover, Func<Task<T>> Raced) Raced<T>(bool afterTheNumberWasTaken, Func<JobHandover, T> racer, long? racersTime = null)
    {
        JobHandover? handover = null;
        Task<T>? raced = null;
        var racing = false;
        void Race()
        {
            racing = true;
            using var running = new ManualResetEventSlim();
            raced = Task.Run(() =>
            {
                running.Set();
                return racer(handover!);
            });
            Assert.True(running.Wait(Patience));
            Assert.False(raced.Wait(Briefly));
        }
        handover = new(
            () =>
            {
                if (racing) return racersTime ?? _now;
                if (!afterTheNumberWasTaken) Race();
                return _now;
            },
            () =>
            {
                var number = ++_observed;
                if (!racing && afterTheNumberWasTaken) Race();
                return number;
            });
        return (handover, () => raced!);
    }

    // ---- building what the Worker holds ----

    /// <summary>A job's ticket without a deadline.</summary>
    private Delivery Job(string key)
    {
        var ticket = new Delivery(new Message(key, new InstanceRef(Workflow), Kinds.Job).AsIssued(), seq: 1);
        (ticket.Ticket, ticket.Key) = (true, key);
        _held.Hold(ticket);
        return ticket;
    }

    /// <summary>A job's ticket with a deadline: also among the timed jobs.</summary>
    private Delivery TimedJob(string key)
    {
        var ticket = Job(key);
        ticket.JobDeadline = Deadline;
        _held.AddTimedJob(ticket);
        return ticket;
    }

    /// <summary>The result as the job's driver makes it: the ticket's message with the kind and payload of a finished job.</summary>
    private static Message Result(Delivery ticket) => ticket.Message with
    {
        Kind = Kinds.JobFinished, Payload = JobResultEncoding.Payload(new JobFinished(ticket.Key!, "\"paid\"", null)),
    };
}
