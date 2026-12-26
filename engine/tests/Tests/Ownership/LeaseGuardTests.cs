using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Ownership;
using Xunit;

namespace Elsa.Workflows.Engine.Tests.Ownership;

/// <summary>
/// Times are milliseconds on the worker's monotonic clock; the lease is ten seconds. The helpers at the end call the
/// guard as the Worker does for a take, a retake, a heartbeat's answer, a stand-down and a hand-over.
/// </summary>
public sealed class LeaseGuardTests
{
    private long _now;
    private long _generation = 1;
    private bool _owns;
    private Action? _duringClockRead;
    private readonly LeaseGuard _guard;

    public LeaseGuardTests() =>
        _guard = new(new() { Monotonic = ReadClock, Lease = TimeSpan.FromSeconds(10) }, () => _generation, () => _owns);

    // ---- the deadline ----

    [Fact]
    public void After_a_take_work_may_start_until_a_lease_after_the_take_was_sent()
    {
        Take(sentAt: 0, answeredAt: 2_000);

        _now = 9_999;
        Assert.True(_guard.MayStartWork(_generation));
        _now = 10_000;
        Assert.False(_guard.MayStartWork(_generation));
    }

    [Fact]
    public void A_heartbeat_answered_in_time_moves_the_deadline_to_a_lease_after_it_was_sent()
    {
        Take(sentAt: 0, answeredAt: 0);

        Heartbeat(sentAt: 5_000, answeredAt: 6_000);

        _now = 14_999;
        Assert.True(_guard.MayStartWork(_generation));
        _now = 15_000;
        Assert.False(_guard.MayStartWork(_generation));
    }

    [Fact]
    public void A_reply_that_arrives_a_lease_after_its_request_was_sent_renews_nothing()
    {
        Take(sentAt: 0, answeredAt: 0);

        Heartbeat(sentAt: 5_000, answeredAt: 15_000);

        Assert.True(_guard.DeadlinePassedAt(10_000));       // the deadline is still the take's, so a request sent from then on extends nothing
    }

    [Fact]
    public void A_reply_that_arrives_a_millisecond_before_a_lease_after_its_request_was_sent_renews()
    {
        Take(sentAt: 0, answeredAt: 0);

        Heartbeat(sentAt: 5_000, answeredAt: 14_999);

        Assert.Equal(1, _guard.MillisecondsLeft());
    }

    [Fact]
    public void An_older_reply_that_arrives_last_does_not_move_the_deadline_back()
    {
        Take(sentAt: 0, answeredAt: 0);
        Heartbeat(sentAt: 6_000, answeredAt: 6_500);

        Retake(sentAt: 3_000, answeredAt: 7_000);

        Assert.Equal(9_000, _guard.MillisecondsLeft());
    }

    [Fact]
    public void A_take_sent_before_a_heartbeat_that_was_answered_first_does_not_move_the_deadline_back()
    {
        Take(sentAt: 0, answeredAt: 0);
        HandOverTheLastPartition();
        Heartbeat(sentAt: 12_000, answeredAt: 12_500);

        Take(sentAt: 11_000, answeredAt: 12_600);

        Assert.Equal(9_400, _guard.MillisecondsLeft());
    }

    [Fact]
    public void A_heartbeat_sent_a_millisecond_before_the_deadline_renews()
    {
        Take(sentAt: 0, answeredAt: 0);

        Heartbeat(sentAt: 9_999, answeredAt: 10_500);

        Assert.Equal(9_499, _guard.MillisecondsLeft());
    }

    [Fact]
    public void A_retake_sent_after_the_deadline_had_passed_extends_nothing_the_worker_holds()
    {
        Take(sentAt: 0, answeredAt: 0);

        Retake(sentAt: 10_000, answeredAt: 10_500);

        Assert.Equal(0, _guard.MillisecondsLeft());
    }

    [Fact]
    public void A_take_into_empty_memory_starts_again_after_the_deadline_had_passed()
    {
        Take(sentAt: 0, answeredAt: 0);
        StandDown();

        Take(sentAt: 12_000, answeredAt: 12_500);

        Assert.Equal(9_500, _guard.MillisecondsLeft());
    }

    [Fact]
    public void A_heartbeat_of_a_worker_that_holds_nothing_renews_also_after_the_deadline_had_passed()
    {
        Take(sentAt: 0, answeredAt: 0);
        HandOverTheLastPartition();

        Heartbeat(sentAt: 12_000, answeredAt: 12_500);

        Assert.Equal(9_500, _guard.MillisecondsLeft());
    }

    [Fact]
    public void The_deadline_has_passed_at_its_own_moment_and_not_before()
    {
        Take(sentAt: 0, answeredAt: 0);

        Assert.False(_guard.DeadlinePassedAt(9_999));
        Assert.True(_guard.DeadlinePassedAt(10_000));
    }

    [Fact]
    public void The_reply_to_a_take_is_in_time_when_it_arrives_less_than_a_lease_after_the_take_was_sent()
    {
        Assert.True(_guard.ReplyInTime(started: 3_000, received: 12_999));
        Assert.False(_guard.ReplyInTime(started: 3_000, received: 13_000));
    }

    [Fact]
    public void The_time_left_counts_down_to_the_deadline()
    {
        Take(sentAt: 0, answeredAt: 0);

        _now = 4_000;
        Assert.Equal(6_000, _guard.MillisecondsLeft());
        _now = 10_000;
        Assert.Equal(0, _guard.MillisecondsLeft());
    }

    [Fact]
    public void The_time_left_does_not_count_a_heartbeat_answered_while_the_clock_is_read()
    {
        Take(sentAt: 0, answeredAt: 0);
        _now = 4_000;
        _duringClockRead = () => Heartbeat(sentAt: 3_000, answeredAt: 4_000);

        Assert.Equal(6_000, _guard.MillisecondsLeft());
    }

    // ---- who may start work ----

    [Fact]
    public void Work_of_an_earlier_period_of_ownership_may_not_start()
    {
        Take(sentAt: 0, answeredAt: 0);
        var earlier = _generation;
        StandDown();
        Take(sentAt: 1_000, answeredAt: 1_000);

        Assert.False(_guard.MayStartWork(earlier));
        Assert.True(_guard.MayStartWork(_generation));
    }

    [Fact]
    public void The_first_period_of_a_worker_that_never_reset_may_start_work()
    {
        _generation = 0;        // a partition that was pending joins without a reset

        Take(sentAt: 0, answeredAt: 0);

        Assert.True(_guard.MayStartWork(_generation));
    }

    [Fact]
    public void A_worker_that_holds_nothing_may_not_start_work()
    {
        Take(sentAt: 0, answeredAt: 0);
        HandOverTheLastPartition();

        Assert.False(_guard.MayStartWork(_generation));
    }

    [Fact]
    public void A_worker_that_holds_nothing_past_the_deadline_is_not_marked_expired()
    {
        Take(sentAt: 0, answeredAt: 0);
        HandOverTheLastPartition();
        _now = 11_000;
        Assert.False(_guard.MayStartWork(_generation));
        Assert.False(_guard.ExpiredIn(_generation));

        Take(sentAt: 12_000, answeredAt: 12_000);       // a partition comes back in the same period

        Assert.True(_guard.MayStartWork(_generation));
    }

    [Fact]
    public void The_worker_gives_up_its_last_partition_while_the_clock_is_read()
    {
        Take(sentAt: 0, answeredAt: 0);
        _duringClockRead = HandOverTheLastPartition;

        Assert.False(_guard.MayStartWork(_generation));
    }

    [Fact]
    public void The_worker_resets_and_takes_again_while_the_clock_is_read()
    {
        Take(sentAt: 0, answeredAt: 0);
        var earlier = _generation;
        _now = 9_000;
        _duringClockRead = () =>
        {
            StandDown();
            Take(sentAt: 9_500, answeredAt: 9_500);
        };

        Assert.False(_guard.MayStartWork(earlier));     // 9,000 is before the new deadline, which is not this period's
        Assert.True(_guard.MayStartWork(_generation));
    }

    [Fact]
    public void A_heartbeat_answered_while_the_clock_is_read_counts()
    {
        Take(sentAt: 0, answeredAt: 0);
        _now = 10_500;
        _duringClockRead = () => Heartbeat(sentAt: 9_000, answeredAt: 10_500);

        Assert.True(_guard.MayStartWork(_generation));
        Assert.True(_guard.Current(_generation));
    }

    // ---- a caller that established ownership itself (a worker result on its sender's thread) ----

    [Fact]
    public void A_caller_that_established_ownership_itself_is_not_asked_about_the_workers_partitions()
    {
        Take(sentAt: 0, answeredAt: 0);
        HandOverTheLastPartition();     // after the caller read its owner

        Assert.True(_guard.MayStartWork(_generation, ownsAtAdmission: true));
    }

    [Fact]
    public void A_caller_that_established_ownership_itself_may_not_start_work_past_the_deadline()
    {
        Take(sentAt: 0, answeredAt: 0);
        _now = 10_000;

        Assert.False(_guard.MayStartWork(_generation, ownsAtAdmission: true));
        Assert.False(_guard.Current(_generation));
    }

    [Fact]
    public void A_caller_that_established_ownership_in_an_earlier_period_may_not_start_work()
    {
        Take(sentAt: 0, answeredAt: 0);
        var earlier = _generation;
        StandDown();
        Take(sentAt: 1_000, answeredAt: 1_000);

        Assert.False(_guard.MayStartWork(earlier, ownsAtAdmission: true));
    }

    // ---- a period that was seen past the deadline ----

    [Fact]
    public void A_renewal_acknowledged_late_does_not_revive_a_period_that_was_seen_past_the_deadline()
    {
        Take(sentAt: 0, answeredAt: 0);
        _now = 11_000;
        Assert.False(_guard.MayStartWork(_generation));     // a job asks, beside the pass

        Heartbeat(sentAt: 9_000, answeredAt: 11_500);       // sent in time and answered within its own lease

        Assert.True(_guard.MillisecondsLeft() > 0);
        Assert.False(_guard.MayStartWork(_generation));
        Assert.True(_guard.ExpiredIn(_generation));
        Assert.False(_guard.Current(_generation));
    }

    [Fact]
    public void A_period_that_another_caller_sees_past_the_deadline_while_the_clock_is_read_may_not_start_work()
    {
        Take(sentAt: 0, answeredAt: 0);
        _now = 9_999;
        _duringClockRead = () =>
        {
            _now = 10_000;
            _guard.MayStartWork(_generation);       // a job asks a millisecond later and records the expiry
        };

        Assert.False(_guard.MayStartWork(_generation));
    }

    [Fact]
    public void A_period_is_not_marked_expired_while_work_may_start()
    {
        Take(sentAt: 0, answeredAt: 0);

        Assert.True(_guard.MayStartWork(_generation));

        Assert.True(_guard.Current(_generation));
    }

    [Fact]
    public void The_period_after_one_that_expired_may_start_work()
    {
        Take(sentAt: 0, answeredAt: 0);
        _now = 11_000;
        Assert.False(_guard.MayStartWork(_generation));
        StandDown();

        Take(sentAt: 12_000, answeredAt: 12_000);

        Assert.True(_guard.MayStartWork(_generation));
        Assert.True(_guard.Current(_generation));
    }

    [Fact]
    public void A_later_period_that_expires_is_recorded_too()
    {
        Take(sentAt: 0, answeredAt: 0);
        _now = 11_000;
        Assert.False(_guard.MayStartWork(_generation));
        StandDown();
        Take(sentAt: 12_000, answeredAt: 12_000);
        _now = 23_000;
        Assert.False(_guard.MayStartWork(_generation));

        Heartbeat(sentAt: 21_000, answeredAt: 23_500);

        Assert.False(_guard.MayStartWork(_generation));
        Assert.True(_guard.ExpiredIn(_generation));
    }

    // ---- the Worker's calls ----

    /// <summary>The clock, with room for what another thread does while it is read: a heartbeat's answer or a stand-down.</summary>
    private long ReadClock()
    {
        var now = _now;
        var during = _duringClockRead;
        _duringClockRead = null;
        during?.Invoke();
        return now;
    }

    /// <summary>A take by a worker that holds nothing: its reply is in time, the partitions join, then the guard is renewed as fresh.</summary>
    private void Take(long sentAt, long answeredAt)
    {
        Assert.False(_owns);
        _now = answeredAt;
        Assert.True(_guard.ReplyInTime(sentAt, _now));
        _owns = true;
        _guard.Renew(sentAt, fresh: true);
    }

    /// <summary>A take beside partitions the worker holds: its reply is in time, and the guard is renewed before the partition joins.</summary>
    private void Retake(long sentAt, long answeredAt)
    {
        Assert.True(_owns);
        _now = answeredAt;
        Assert.True(_guard.ReplyInTime(sentAt, _now));
        _guard.Renew(sentAt);
    }

    /// <summary>The answer to the node's heartbeat: an owner's heartbeat that was sent past the deadline is dropped before it renews.</summary>
    private void Heartbeat(long sentAt, long answeredAt)
    {
        _now = answeredAt;
        if (_owns && _guard.DeadlinePassedAt(sentAt)) return;
        _guard.Renew(sentAt);
    }

    /// <summary>A reset: the worker holds nothing and its next period of ownership starts.</summary>
    private void StandDown()
    {
        _owns = false;
        _generation++;
    }

    /// <summary>A hand-over of the last partition: the worker holds nothing in the same period of ownership.</summary>
    private void HandOverTheLastPartition() => _owns = false;
}
