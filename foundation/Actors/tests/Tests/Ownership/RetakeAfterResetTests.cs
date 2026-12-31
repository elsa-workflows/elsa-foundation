using Elsa.Actors.Ownership;
using Xunit;

namespace Elsa.Actors.Tests.Ownership;

/// <summary>
/// Every case calls the retake in an order the Worker can: it begins with the partitions the worker held at the reset
/// and still wants, partitions are handed over or everything is released while it is in flight, and it is answered or
/// abandoned. Where a case needs a state with no known path in the Worker, a comment says so.
/// </summary>
public sealed class RetakeAfterResetTests
{
    private const long Lease = 1_000;
    private readonly RetakeAfterReset _retake = new();

    // ---- in flight ----

    [Fact]
    public void No_retake_is_in_flight_before_one_begins()
    {
        Assert.False(_retake.InFlight);
        Assert.Empty(_retake.Partitions);
        Assert.False(_retake.Hangs(now: 5_000, Lease));
    }

    [Fact]
    public void A_retake_that_began_is_in_flight_for_its_partitions()
    {
        _retake.Begin([3, 1], now: 40);

        Assert.True(_retake.InFlight);
        Assert.Equal([1, 3], _retake.Partitions.Order());
    }

    [Fact]
    public void An_answered_retake_is_no_longer_in_flight()
    {
        _retake.Begin([1, 2], now: 40);

        _retake.Answered(asked: [Fence(1, 5), Fence(2, 7)], taken: [Fence(1, 6), Fence(2, 8)]);

        Assert.False(_retake.InFlight);
        Assert.Empty(_retake.Partitions);
    }

    [Fact]
    public void An_abandoned_retake_is_no_longer_in_flight()
    {
        _retake.Begin([1, 2], now: 40);

        _retake.Abandon();

        Assert.False(_retake.InFlight);
        Assert.Empty(_retake.Partitions);
    }

    // ---- hanging ----

    [Fact]
    public void A_retake_does_not_hang_before_a_lease_has_passed_since_it_began()
    {
        _retake.Begin([1, 2], now: 40);

        Assert.False(_retake.Hangs(now: 40 + Lease - 1, Lease));
    }

    [Fact]
    public void A_retake_hangs_once_a_lease_has_passed_since_it_began()
    {
        _retake.Begin([1, 2], now: 40);

        Assert.True(_retake.Hangs(now: 40 + Lease, Lease));
    }

    [Fact]
    public void A_later_retake_hangs_a_lease_after_its_own_beginning()
    {
        _retake.Begin([1, 2], now: 40);
        _retake.Answered(asked: [Fence(1, 5), Fence(2, 7)], taken: [Fence(1, 6), Fence(2, 8)]);

        _retake.Begin([1, 2], now: 900);

        Assert.False(_retake.Hangs(now: 40 + Lease, Lease));
        Assert.True(_retake.Hangs(now: 900 + Lease, Lease));
    }

    [Fact]
    public void An_answered_retake_does_not_hang()
    {
        _retake.Begin([1, 2], now: 40);

        _retake.Answered(asked: [Fence(1, 5), Fence(2, 7)], taken: null);

        Assert.False(_retake.Hangs(now: 40 + Lease, Lease));
    }

    [Fact]
    public void An_abandoned_retake_does_not_hang()
    {
        _retake.Begin([1, 2], now: 40);

        _retake.Abandon();

        Assert.False(_retake.Hangs(now: 40 + Lease, Lease));
    }

    // ---- the answer ----

    [Fact]
    public void An_answered_retake_installs_what_it_took_at_the_new_epochs()
    {
        _retake.Begin([1, 2], now: 40);

        var (installed, returning) = _retake.Answered(asked: [Fence(1, 5), Fence(2, 7)], taken: [Fence(2, 8), Fence(1, 6)]);

        Assert.Equal([Fence(2, 8), Fence(1, 6)], installed);
        Assert.Empty(returning);
    }

    [Fact]
    public void A_partition_the_store_did_not_give_back_is_neither_installed_nor_returned()
    {
        _retake.Begin([1, 2, 3], now: 40);
        _retake.GiveUp([2]);

        var (installed, returning) = _retake.Answered(asked: [Fence(1, 5), Fence(2, 7), Fence(3, 9)], taken: [Fence(1, 6), Fence(3, 10)]);

        Assert.Equal([Fence(1, 6), Fence(3, 10)], installed);
        Assert.Empty(returning);
    }

    [Fact]
    public void A_retake_whose_call_failed_installs_nothing_and_returns_nothing()
    {
        _retake.Begin([1, 2], now: 40);

        var (installed, returning) = _retake.Answered(asked: [Fence(1, 5), Fence(2, 7)], taken: null);

        Assert.Empty(installed);
        Assert.Empty(returning);
    }

    // ---- given up while in flight ----

    [Fact]
    public void A_partition_given_up_while_the_retake_is_in_flight_is_returned_at_its_new_epoch_and_the_rest_are_installed()
    {
        _retake.Begin([1, 2, 3], now: 40);
        _retake.GiveUp([2]);

        var (installed, returning) = _retake.Answered(asked: [Fence(1, 5), Fence(2, 7), Fence(3, 9)], taken: [Fence(1, 6), Fence(2, 8), Fence(3, 10)]);

        Assert.Equal([Fence(1, 6), Fence(3, 10)], installed);
        Assert.Equal([Fence(2, 8)], returning);
    }

    [Fact]
    public void A_partition_given_up_while_a_retake_whose_call_failed_was_in_flight_is_returned_at_the_epoch_it_was_asked_for()
    {
        _retake.Begin([1, 2, 3], now: 40);
        _retake.GiveUp([2]);
        _retake.GiveUp([3]);

        var (installed, returning) = _retake.Answered(asked: [Fence(1, 5), Fence(2, 7), Fence(3, 9)], taken: null);

        Assert.Empty(installed);
        Assert.Equal([Fence(2, 7), Fence(3, 9)], returning);
    }

    [Fact]
    public void A_retake_during_which_everything_was_released_returns_all_it_took()
    {
        _retake.Begin([1, 2, 3], now: 40);
        _retake.GiveUpAll();

        var (installed, returning) = _retake.Answered(asked: [Fence(1, 5), Fence(2, 7), Fence(3, 9)], taken: [Fence(1, 6), Fence(3, 10)]);

        Assert.Empty(installed);
        Assert.Equal([Fence(1, 6), Fence(3, 10)], returning);
    }

    [Fact]
    public void A_retake_whose_call_failed_and_during_which_everything_was_released_returns_all_it_asked_for()
    {
        _retake.Begin([1, 2], now: 40);
        _retake.GiveUpAll();

        var (installed, returning) = _retake.Answered(asked: [Fence(1, 5), Fence(2, 7)], taken: null);

        Assert.Empty(installed);
        Assert.Equal([Fence(1, 5), Fence(2, 7)], returning);
    }

    [Fact]
    public void A_partition_given_up_that_the_retake_did_not_ask_for_changes_nothing_of_its_answer()
    {
        _retake.Begin([1, 2], now: 40);
        _retake.GiveUp([7]);

        var (installed, returning) = _retake.Answered(asked: [Fence(1, 5), Fence(2, 7)], taken: [Fence(1, 6), Fence(2, 8)]);

        Assert.Equal([Fence(1, 6), Fence(2, 8)], installed);
        Assert.Empty(returning);
    }

    [Fact]
    public void A_retake_stays_in_flight_for_all_its_partitions_when_some_are_given_up()
    {
        _retake.Begin([1, 2], now: 40);

        _retake.GiveUp([2]);

        Assert.True(_retake.InFlight);
        Assert.Equal([1, 2], _retake.Partitions.Order());
        Assert.False(_retake.Hangs(now: 40 + Lease - 1, Lease));
        Assert.True(_retake.Hangs(now: 40 + Lease, Lease));
    }

    [Fact]
    public void A_retake_stays_in_flight_for_all_its_partitions_when_everything_is_released()
    {
        _retake.Begin([1, 2], now: 40);

        _retake.GiveUpAll();

        Assert.True(_retake.InFlight);
        Assert.Equal([1, 2], _retake.Partitions.Order());
        Assert.False(_retake.Hangs(now: 40 + Lease - 1, Lease));
        Assert.True(_retake.Hangs(now: 40 + Lease, Lease));
    }

    // ---- the next retake ----

    [Fact]
    public void What_was_given_up_during_an_answered_retake_is_not_given_up_in_the_next()
    {
        _retake.Begin([1, 2], now: 40);
        _retake.GiveUp([2]);
        _retake.Answered(asked: [Fence(1, 5), Fence(2, 7)], taken: [Fence(1, 6), Fence(2, 8)]);

        _retake.Begin([1, 2], now: 900);
        var (installed, returning) = _retake.Answered(asked: [Fence(1, 6), Fence(2, 9)], taken: [Fence(1, 7), Fence(2, 10)]);

        Assert.Equal([Fence(1, 7), Fence(2, 10)], installed);
        Assert.Empty(returning);
    }

    [Fact]
    public void What_was_given_up_during_an_abandoned_retake_is_not_given_up_in_the_next()
    {
        // No known path in the Worker: no hand-over runs between the beginning of a retake and its abandoning.
        _retake.Begin([1, 2], now: 40);
        _retake.GiveUp([2]);
        _retake.Abandon();

        _retake.Begin([1, 2], now: 900);
        var (installed, returning) = _retake.Answered(asked: [Fence(1, 6), Fence(2, 8)], taken: [Fence(1, 7), Fence(2, 9)]);

        Assert.Equal([Fence(1, 7), Fence(2, 9)], installed);
        Assert.Empty(returning);
    }

    [Fact]
    public void A_release_of_everything_during_an_answered_retake_does_not_cancel_the_next()
    {
        _retake.Begin([1, 2], now: 40);
        _retake.GiveUpAll();
        _retake.Answered(asked: [Fence(1, 5), Fence(2, 7)], taken: [Fence(1, 6), Fence(2, 8)]);

        _retake.Begin([1, 2], now: 900);
        var (installed, returning) = _retake.Answered(asked: [Fence(1, 7), Fence(2, 9)], taken: [Fence(1, 8), Fence(2, 10)]);

        Assert.Equal([Fence(1, 8), Fence(2, 10)], installed);
        Assert.Empty(returning);
    }

    [Fact]
    public void A_release_of_everything_during_an_abandoned_retake_does_not_cancel_the_next()
    {
        _retake.Begin([1, 2], now: 40);
        _retake.GiveUpAll();
        _retake.Abandon();

        _retake.Begin([1, 2], now: 900);
        var (installed, returning) = _retake.Answered(asked: [Fence(1, 6), Fence(2, 8)], taken: [Fence(1, 7), Fence(2, 9)]);

        Assert.Equal([Fence(1, 7), Fence(2, 9)], installed);
        Assert.Empty(returning);
    }

    [Fact]
    public void A_retake_that_begins_while_another_is_in_flight_adds_its_partitions_and_counts_the_lease_from_its_own_beginning()
    {
        // No host is known to do this. The Worker's code allows it: a worker with fixed partitions takes between the
        // beginning of a hand-over's retake and that retake's call, and a refused commit then begins a second retake.
        _retake.Begin([1, 2], now: 40);

        _retake.Begin([3, 4], now: 900);

        Assert.Equal([1, 2, 3, 4], _retake.Partitions.Order());
        Assert.False(_retake.Hangs(now: 40 + Lease, Lease));
        Assert.True(_retake.Hangs(now: 900 + Lease, Lease));
    }

    [Fact]
    public void A_retake_that_begins_while_another_is_in_flight_forgets_a_release_of_everything_but_not_a_hand_over()
    {
        // The same state as in the case above, and no hand-over is known to run before the second beginning.
        _retake.Begin([1, 2], now: 40);
        _retake.GiveUp([2]);
        _retake.GiveUpAll();

        _retake.Begin([2, 3], now: 900);
        var (installed, returning) = _retake.Answered(asked: [Fence(2, 7), Fence(3, 9)], taken: [Fence(2, 8), Fence(3, 10)]);

        Assert.Equal([Fence(3, 10)], installed);
        Assert.Equal([Fence(2, 8)], returning);
    }

    private static PartitionFence Fence(int partition, long epoch) => new(partition, epoch, 0);
}
