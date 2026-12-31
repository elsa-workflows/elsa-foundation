using Elsa.Actors.Ownership;
using Elsa.Actors.Partitions;
using Xunit;

namespace Elsa.Actors.Tests.Ownership;

/// <summary>
/// Every case calls the claims in an order the Worker can: a gain or a retake begins, is answered or not, and ends;
/// the guard stands held partitions down; the host asks for partitions; partitions are handed over or everything is
/// released. Where a case needs a state with no known path in the Worker, a comment says so.
/// </summary>
public sealed class PartitionClaimsTests
{
    private readonly PartitionClaims _claims = new();
    private readonly SortedDictionary<int, HeldPartition> _held = [];

    // ---- pending ----

    [Fact]
    public void Partitions_the_guard_stood_down_are_pending_at_the_epochs_they_were_held()
    {
        _claims.StoodDown([Fence(2, 3), Fence(1, 5)], givingUp: _ => false);

        Assert.Equal([(1, 5L), (2, 3L)], Pending());
        Assert.Empty(_claims.PendingGivenUp());
    }

    [Fact]
    public void A_take_answered_too_late_leaves_its_partitions_pending_at_the_new_epochs()
    {
        _claims.AnsweredLate([Fence(4, 2), Fence(1, 6)]);

        Assert.Equal([(1, 6L), (4, 2L)], Pending());
        Assert.Empty(_claims.PendingGivenUp());
    }

    [Fact]
    public void Retired_partitions_are_no_longer_pending_and_the_rest_stay()
    {
        StoodDown(Fence(1, 5), Fence(2, 3), Fence(3, 9));

        _claims.Retire([1, 3]);

        Assert.Equal([(2, 3L)], Pending());
    }

    // ---- the host asks ----

    [Fact]
    public void The_host_that_asks_for_partitions_is_told_the_pending_ones_among_them_in_the_order_asked()
    {
        StoodDown(Fence(1, 5), Fence(2, 3), Fence(3, 9));

        var pending = _claims.AskedFor([3, 8, 1]);

        Assert.Equal([3, 1], pending);
        Assert.Equal([(1, 5L), (2, 3L), (3, 9L)], Pending());
    }

    [Fact]
    public void A_partition_the_host_asks_for_again_is_no_longer_given_up()
    {
        _claims.StoodDown([Fence(1, 5), Fence(2, 3)], givingUp: _ => true);

        _claims.AskedFor([1]);

        Assert.Equal([2], _claims.PendingGivenUp());
    }

    // ---- a gain ----

    [Fact]
    public void A_gain_is_cold_when_the_worker_holds_nothing_and_nothing_is_pending()
    {
        _claims.BeginGain([1, 2], holdsAny: false);

        Assert.Equal([1, 2], _claims.BeingTaken);
        Assert.True(_claims.ColdGain);
    }

    [Fact]
    public void A_gain_is_not_cold_when_the_worker_holds_a_partition()
    {
        _claims.BeginGain([1, 2], holdsAny: true);

        Assert.Equal([1, 2], _claims.BeingTaken);
        Assert.False(_claims.ColdGain);
    }

    [Fact]
    public void A_gain_is_not_cold_while_a_partition_is_pending()
    {
        StoodDown(Fence(7, 4));

        _claims.BeginGain([1], holdsAny: false);

        Assert.False(_claims.ColdGain);
    }

    [Fact]
    public void A_gain_answered_in_time_installs_what_it_took()
    {
        _claims.BeginGain([1, 2], holdsAny: true);

        var (installed, returning) = _claims.GainAnswered([Fence(1, 5), Fence(2, 3)], current: true, timely: true);

        Assert.Equal([Fence(1, 5), Fence(2, 3)], installed);
        Assert.Empty(returning);
        Assert.Empty(Pending());
    }

    [Fact]
    public void A_gain_answered_too_late_leaves_what_it_took_pending_at_the_new_epochs()
    {
        _claims.BeginGain([1, 2], holdsAny: true);

        var (installed, returning) = _claims.GainAnswered([Fence(1, 5), Fence(2, 3)], current: true, timely: false);

        Assert.Empty(installed);
        Assert.Empty(returning);
        Assert.Equal([(1, 5L), (2, 3L)], Pending());
        Assert.Empty(_claims.PendingGivenUp());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_gain_answered_when_the_worker_is_no_longer_current_returns_what_it_took(bool timely)
    {
        _claims.BeginGain([1, 2], holdsAny: true);

        var (installed, returning) = _claims.GainAnswered([Fence(1, 5), Fence(2, 3)], current: false, timely);

        Assert.Empty(installed);
        Assert.Equal([Fence(1, 5), Fence(2, 3)], returning);
        Assert.Empty(Pending());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_partition_handed_over_during_its_gain_is_returned_and_the_others_are_not(bool timely)
    {
        _claims.BeginGain([1, 2], holdsAny: true);
        _claims.GiveUp([2]);

        var (installed, returning) = _claims.GainAnswered([Fence(1, 5), Fence(2, 3)], current: true, timely);

        PartitionFence[] installedInTime = timely ? [Fence(1, 5)] : [];
        (int, long)[] pendingWhenLate = timely ? [] : [(1, 5L)];
        Assert.Equal([Fence(2, 3)], returning);
        Assert.Equal(installedInTime, installed);
        Assert.Equal(pendingWhenLate, Pending());
    }

    [Fact]
    public void A_gain_that_ended_is_no_longer_in_flight_nor_cold()
    {
        _claims.BeginGain([1, 2], holdsAny: false);
        _claims.GainAnswered([Fence(1, 5), Fence(2, 3)], current: true, timely: true);

        _claims.EndGain();

        Assert.Empty(_claims.BeingTaken);
        Assert.False(_claims.ColdGain);
    }

    [Fact]
    public void A_partition_given_up_during_a_gain_is_no_longer_given_up_once_the_gain_ended()
    {
        _claims.BeginGain([1], holdsAny: true);
        _claims.GiveUp([1]);
        _claims.EndGain();      // the take's reply was lost

        // No known path in the Worker: a partition becomes pending only after the host asked for it, which takes the
        // mark off as well. The stand-down shows that the mark went with the gain.
        StoodDown(Fence(1, 5));

        Assert.Empty(_claims.PendingGivenUp());
    }

    [Fact]
    public void A_pending_partition_given_up_during_a_gain_of_others_stays_given_up_when_the_gain_ends()
    {
        // The host releases everything while a gain is in flight: the pending partition's retake cannot run yet.
        StoodDown(Fence(1, 5));
        _claims.BeginGain([4], holdsAny: false);
        _claims.GiveUpAll();

        _claims.EndGain();

        Assert.Equal([1], _claims.PendingGivenUp());
    }

    // ---- a retake of pending partitions ----

    [Fact]
    public void A_retake_asks_for_the_pending_partitions_among_those_given_at_their_pending_epochs()
    {
        StoodDown(Fence(1, 5), Fence(2, 3), Fence(3, 9));

        var asked = _claims.BeginRetake([3, 8, 1], _held);

        Assert.Equal([Fence(3, 9), Fence(1, 5)], asked);
        Assert.Equal([3, 1], _claims.BeingTaken);
        Assert.False(_claims.ColdGain);
    }

    [Fact]
    public void A_retake_with_nothing_to_ask_for_does_not_begin()
    {
        StoodDown(Fence(1, 5));

        var asked = _claims.BeginRetake([8], _held);

        Assert.Empty(asked);
        Assert.Empty(_claims.BeingTaken);
    }

    [Fact]
    public void A_retake_does_not_ask_for_a_partition_the_worker_holds()
    {
        // A partition is both held and pending between the guard's stand-down and the reset that follows it. No
        // caller is known to begin a retake in that window.
        StoodDown(Fence(1, 5), Fence(2, 3));
        _held[1] = new(5, position: 0);

        var asked = _claims.BeginRetake([1, 2], _held);

        Assert.Equal([Fence(2, 3)], asked);
        Assert.Equal([2], _claims.BeingTaken);
    }

    [Fact]
    public void A_retake_answered_in_time_installs_what_it_took_and_none_of_its_partitions_stays_pending()
    {
        StoodDown(Fence(1, 5), Fence(2, 3), Fence(3, 9));
        var asked = _claims.BeginRetake([1, 2], _held);

        var (installed, returning) = _claims.RetakeAnswered(asked, [Fence(1, 6), Fence(2, 4)], current: true, timely: true);

        Assert.Equal([Fence(1, 6), Fence(2, 4)], installed);
        Assert.Empty(returning);
        Assert.Equal([(3, 9L)], Pending());
    }

    [Fact]
    public void A_partition_the_store_refused_to_a_retake_is_no_longer_pending()
    {
        StoodDown(Fence(1, 5), Fence(2, 3));
        var asked = _claims.BeginRetake([1, 2], _held);

        var (installed, returning) = _claims.RetakeAnswered(asked, [Fence(2, 4)], current: true, timely: true);

        Assert.Equal([Fence(2, 4)], installed);
        Assert.Empty(returning);
        Assert.Empty(Pending());
    }

    [Fact]
    public void A_retake_answered_too_late_leaves_what_it_took_pending_at_the_new_epochs()
    {
        StoodDown(Fence(1, 5), Fence(2, 3));
        var asked = _claims.BeginRetake([1, 2], _held);

        var (installed, returning) = _claims.RetakeAnswered(asked, [Fence(2, 4)], current: true, timely: false);

        Assert.Empty(installed);
        Assert.Empty(returning);
        Assert.Equal([(2, 4L)], Pending());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_retake_answered_when_the_worker_is_no_longer_current_returns_what_it_took(bool timely)
    {
        StoodDown(Fence(1, 5), Fence(2, 3));
        var asked = _claims.BeginRetake([1, 2], _held);

        var (installed, returning) = _claims.RetakeAnswered(asked, [Fence(1, 6), Fence(2, 4)], current: false, timely);

        Assert.Empty(installed);
        Assert.Equal([Fence(1, 6), Fence(2, 4)], returning);
        Assert.Empty(Pending());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_pending_partition_that_was_handed_over_is_returned_by_its_retake_at_the_new_epoch(bool handedOverDuringTheRetake)
    {
        StoodDown(Fence(1, 5), Fence(2, 3));
        if (!handedOverDuringTheRetake) _claims.GiveUp([1]);
        var asked = _claims.BeginRetake([1, 2], _held);
        if (handedOverDuringTheRetake) _claims.GiveUp([1]);

        var (installed, returning) = _claims.RetakeAnswered(asked, [Fence(1, 6), Fence(2, 4)], current: true, timely: true);

        Assert.Equal([Fence(2, 4)], installed);
        Assert.Equal([Fence(1, 6)], returning);
        Assert.Empty(Pending());
    }

    [Fact]
    public void A_partition_given_up_before_its_retake_is_no_longer_given_up_once_the_retake_was_answered()
    {
        StoodDown(Fence(1, 5));
        _claims.GiveUp([1]);
        var asked = _claims.BeginRetake([1], _held);
        _claims.RetakeAnswered(asked, [Fence(1, 6)], current: true, timely: true);
        _claims.EndRetake();

        // No known path in the Worker, as for a gain: the stand-down shows that the mark went with the answer.
        StoodDown(Fence(1, 7));

        Assert.Empty(_claims.PendingGivenUp());
    }

    [Fact]
    public void A_pending_partition_that_is_given_up_stays_given_up_when_the_retake_of_another_is_answered()
    {
        StoodDown(Fence(1, 5), Fence(2, 3));
        _claims.GiveUp([2]);
        var asked = _claims.BeginRetake([1], _held);

        _claims.RetakeAnswered(asked, [Fence(1, 6)], current: true, timely: true);
        _claims.EndRetake();

        Assert.Equal([(2, 3L)], Pending());
        Assert.Equal([2], _claims.PendingGivenUp());
    }

    [Fact]
    public void An_unanswered_retake_leaves_its_partitions_pending_and_given_up_if_they_were()
    {
        StoodDown(Fence(1, 5), Fence(2, 3));
        _claims.GiveUp([1]);
        _claims.BeginRetake([1, 2], _held);

        _claims.EndRetake();        // the retake's reply was lost

        Assert.Empty(_claims.BeingTaken);
        Assert.Equal([(1, 5L), (2, 3L)], Pending());
        Assert.Equal([1], _claims.PendingGivenUp());
    }

    // ---- given up ----

    [Fact]
    public void A_release_of_everything_gives_up_what_is_pending_and_what_is_being_taken()
    {
        StoodDown(Fence(1, 5), Fence(2, 3));
        _claims.BeginGain([4], holdsAny: false);

        _claims.GiveUpAll();

        Assert.Equal([1, 2], _claims.PendingGivenUp());
        var (installed, returning) = _claims.GainAnswered([Fence(4, 8)], current: true, timely: true);
        Assert.Empty(installed);
        Assert.Equal([Fence(4, 8)], returning);
    }

    [Fact]
    public void Of_the_pending_partitions_only_those_handed_over_are_given_up()
    {
        StoodDown(Fence(1, 5), Fence(2, 3));

        _claims.GiveUp([2]);

        Assert.Equal([2], _claims.PendingGivenUp());
    }

    [Fact]
    public void A_held_partition_whose_hand_over_did_not_complete_is_not_given_up_when_the_guard_stands_it_down_later()
    {
        // A hand-over of partition 3 that was cancelled: the worker still holds it afterwards.
        _claims.GiveUp([3]);

        StoodDown(Fence(3, 4));

        Assert.Equal([(3, 4L)], Pending());
        Assert.Empty(_claims.PendingGivenUp());
    }

    [Fact]
    public void Of_the_partitions_the_guard_stands_down_those_the_worker_was_giving_up_are_given_up()
    {
        _claims.StoodDown([Fence(1, 5), Fence(2, 3), Fence(3, 9)], givingUp: partition => partition is 2 or 3);

        Assert.Equal([(1, 5L), (2, 3L), (3, 9L)], Pending());
        Assert.Equal([2, 3], _claims.PendingGivenUp());
    }

    private static PartitionFence Fence(int partition, long epoch) => new(partition, epoch, 0);

    /// <summary>The guard stands these held partitions down while the worker gives none of them up.</summary>
    private void StoodDown(params PartitionFence[] held) => _claims.StoodDown(held, givingUp: _ => false);

    private IEnumerable<(int Partition, long Epoch)> Pending() => _claims.Pending.Select(entry => (entry.Key, entry.Value));
}
