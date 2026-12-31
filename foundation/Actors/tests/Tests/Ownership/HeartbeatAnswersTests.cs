using Elsa.Actors.Ownership;
using Elsa.Actors.Partitions;
using Xunit;

namespace Elsa.Actors.Tests.Ownership;

/// <summary>
/// The fields stand for what the Worker keeps: the partitions it holds and the pending ones, each with its epoch,
/// and its count of takes. Every case stays within one period of ownership: the Worker hands an answer over only in
/// the period its heartbeat was sent in, and judges it only then. The helpers at the end are named after the ways
/// the cases use in which the Worker changes those partitions within a period: a gain adds a partition, a quiet
/// hand-over stands one down without a reset, and a take that was answered late leaves its partition pending at the new epoch. A gain and
/// a late take are takes, so each counts as one.
/// </summary>
public sealed class HeartbeatAnswersTests
{
    private readonly SortedDictionary<int, HeldPartition> _held = [];
    private readonly SortedDictionary<int, long> _pending = [];
    private readonly HeartbeatAnswers _answers = new();
    private long _takesStarted;
    private bool _taking;

    // ---- which answer waits ----

    [Fact]
    public void An_answer_that_lists_what_the_worker_holds_does_not_wait()
    {
        Gain(1, epoch: 5);
        Gain(2, epoch: 3);

        Arrives(Heartbeat(at: 100), Lists((1, 5), (2, 3)));

        Assert.False(_answers.AnyWaiting);
        Assert.Null(_answers.WaitingSentAt);
        Assert.Null(_answers.Take());
    }

    [Fact]
    public void An_answer_that_omits_a_partition_the_worker_holds_waits_with_what_it_was_given()
    {
        Gain(1, epoch: 5);
        Gain(2, epoch: 3);
        var sent = Heartbeat(at: 100);
        Func<int, bool> sibling = _ => false;

        _answers.Arrived(sent, Lists((2, 3)), sibling, _held, anyPending: false);

        Assert.True(_answers.AnyWaiting);
        Assert.Equal(100, _answers.WaitingSentAt);
        var waiting = _answers.Take()!;
        Assert.Same(sent, waiting.Sent);
        Assert.Same(sibling, waiting.Sibling);
        Assert.Equal([(2, 3L)], Rows(waiting));
    }

    [Fact]
    public void An_answer_that_lists_a_row_waits_for_a_worker_that_holds_nothing()
    {
        Arrives(Heartbeat(at: 100), Lists((7, 4)));

        Assert.True(_answers.AnyWaiting);
    }

    [Fact]
    public void An_answer_waits_while_a_partition_is_pending()
    {
        Gain(1, epoch: 5);
        LateTakeLeavesPending(2, epoch: 3);

        Arrives(Heartbeat(at: 100), Lists((1, 5)));

        Assert.True(_answers.AnyWaiting);
    }

    [Fact]
    public void An_answer_waits_when_the_worker_gained_a_partition_since_the_heartbeat_was_sent()
    {
        Gain(1, epoch: 5);
        var sent = Heartbeat(at: 100);
        Gain(2, epoch: 3);      // the gain landed in the store before the heartbeat read it

        Arrives(sent, Lists((1, 5), (2, 3)));

        Assert.True(_answers.AnyWaiting);
    }

    [Fact]
    public void An_answer_waits_when_it_lists_a_partition_at_an_epoch_the_worker_no_longer_holds_it_at()
    {
        Gain(1, epoch: 5);
        Gain(2, epoch: 3);
        var sent = Heartbeat(at: 100);
        QuietHandOver(1);
        Gain(1, epoch: 6);      // handed over and gained again after the heartbeat read the store

        Arrives(sent, Lists((1, 5), (2, 3)));

        Assert.True(_answers.AnyWaiting);
    }

    [Fact]
    public void An_answer_waits_when_the_worker_held_a_partition_at_another_epoch_when_the_heartbeat_was_sent()
    {
        Gain(1, epoch: 5);
        Gain(2, epoch: 3);
        var sent = Heartbeat(at: 100);
        QuietHandOver(1);
        Gain(1, epoch: 6);      // handed over and gained again before the heartbeat read the store

        Arrives(sent, Lists((1, 6), (2, 3)));

        Assert.True(_answers.AnyWaiting);
    }

    [Fact]
    public void An_answer_with_nothing_to_ask_ends_the_wait_of_an_older_one()
    {
        Gain(1, epoch: 5);
        Arrives(Heartbeat(at: 100), Lists());

        Arrives(Heartbeat(at: 200), Lists((1, 5)));

        Assert.False(_answers.AnyWaiting);
    }

    [Fact]
    public void A_newer_answer_replaces_the_one_that_waits()
    {
        Gain(1, epoch: 5);
        Arrives(Heartbeat(at: 100), Lists());

        Arrives(Heartbeat(at: 200), Lists((1, 7)));

        Assert.Equal(200, _answers.WaitingSentAt);
        Assert.Equal([(1, 7L)], Rows(_answers.Take()!));
    }

    [Fact]
    public void An_older_answer_that_arrives_last_does_not_replace_the_one_that_waits()
    {
        Gain(1, epoch: 5);
        var older = Heartbeat(at: 100);
        Arrives(Heartbeat(at: 200), Lists());

        Arrives(older, Lists((1, 7)));

        Assert.Equal(200, _answers.WaitingSentAt);
        Assert.Empty(_answers.Take()!.Listed);
    }

    [Fact]
    public void An_older_answer_with_nothing_to_ask_does_not_end_the_wait_of_a_newer_one()
    {
        Gain(1, epoch: 5);
        var older = Heartbeat(at: 100);
        Arrives(Heartbeat(at: 200), Lists());

        Arrives(older, Lists((1, 5)));

        Assert.Equal(200, _answers.WaitingSentAt);
    }

    [Fact]
    public void Of_two_answers_sent_at_the_same_time_the_one_that_arrives_last_waits()
    {
        Gain(1, epoch: 5);
        Arrives(Heartbeat(at: 100), Lists());

        Arrives(Heartbeat(at: 100), Lists((1, 7)));

        Assert.Equal([(1, 7L)], Rows(_answers.Take()!));
    }

    // ---- taking an answer for a judgement ----

    [Fact]
    public void The_waiting_answer_is_taken_once()
    {
        Gain(1, epoch: 5);
        Arrives(Heartbeat(at: 100), Lists());

        Assert.NotNull(_answers.Take());

        Assert.False(_answers.AnyWaiting);
        Assert.Null(_answers.WaitingSentAt);
        Assert.Null(_answers.Take());
    }

    [Fact]
    public void An_answer_sent_before_one_that_was_taken_does_not_wait()
    {
        Gain(1, epoch: 5);
        var older = Heartbeat(at: 199);
        Arrives(Heartbeat(at: 200), Lists());
        _answers.Take();

        Arrives(older, Lists());

        Assert.False(_answers.AnyWaiting);
    }

    [Fact]
    public void An_answer_sent_at_the_time_of_one_that_was_taken_waits()
    {
        Gain(1, epoch: 5);
        Arrives(Heartbeat(at: 200), Lists());
        _answers.Take();

        Arrives(Heartbeat(at: 200), Lists());

        Assert.True(_answers.AnyWaiting);
    }

    // ---- putting a taken answer back ----

    [Fact]
    public void A_taken_answer_that_is_put_back_waits_again()
    {
        Gain(1, epoch: 5);
        Arrives(Heartbeat(at: 100), Lists());
        var taken = _answers.Take();

        Assert.Same(taken, _answers.PutBackTaken());

        Assert.Equal(100, _answers.WaitingSentAt);
        Assert.Same(taken, _answers.Take());
    }

    [Fact]
    public void A_taken_answer_is_not_put_back_over_one_that_came_to_wait_since()
    {
        Gain(1, epoch: 5);
        Arrives(Heartbeat(at: 100), Lists());
        var taken = _answers.Take();
        Arrives(Heartbeat(at: 200), Lists());

        Assert.Same(taken, _answers.PutBackTaken());

        Assert.Equal(200, _answers.WaitingSentAt);
    }

    [Fact]
    public void Nothing_is_put_back_once_the_taken_answer_was_forgotten()
    {
        Gain(1, epoch: 5);
        Arrives(Heartbeat(at: 100), Lists());
        _answers.Take();
        _answers.ForgetTaken();

        Assert.Null(_answers.PutBackTaken());

        Assert.False(_answers.AnyWaiting);
    }

    [Fact]
    public void An_answer_that_was_put_back_is_not_put_back_again_without_being_taken_again()
    {
        Gain(1, epoch: 5);
        Arrives(Heartbeat(at: 100), Lists());
        _answers.Take();
        _answers.PutBackTaken();

        Assert.Null(_answers.PutBackTaken());

        Assert.Equal(100, _answers.WaitingSentAt);
    }

    [Fact]
    public void A_taken_answer_is_put_back_after_a_newer_one_with_nothing_to_ask_arrived()
    {
        Gain(1, epoch: 5);
        Arrives(Heartbeat(at: 100), Lists((1, 5), (7, 4)));
        var taken = _answers.Take();
        Arrives(Heartbeat(at: 200), Lists((1, 5)));

        Assert.Same(taken, _answers.PutBackTaken());

        Assert.Equal(100, _answers.WaitingSentAt);
    }

    [Fact]
    public void Nothing_is_put_back_when_no_answer_was_taken()
    {
        Gain(1, epoch: 5);
        Arrives(Heartbeat(at: 100), Lists());

        Assert.Null(_answers.PutBackTaken());

        Assert.Equal(100, _answers.WaitingSentAt);
    }

    // ---- the judgement: pending partitions ----

    [Fact]
    public void A_pending_partition_the_answer_lists_at_its_pending_epoch_is_to_be_taken_back_and_is_not_retired()
    {
        LateTakeLeavesPending(1, epoch: 5);
        LateTakeLeavesPending(2, epoch: 3);
        LateTakeLeavesPending(4, epoch: 8);

        var judgement = Judged(Heartbeat(at: 100), Lists((2, 3), (4, 8)));

        Assert.Equal([2, 4], judgement.Retake);
        Assert.Equal([1], judgement.Retired);
        Assert.Empty(judgement.Release);
    }

    [Fact]
    public void A_pending_partition_the_answer_omits_is_retired_when_it_was_pending_at_that_epoch_at_the_send()
    {
        LateTakeLeavesPending(1, epoch: 5);

        var judgement = Judged(Heartbeat(at: 100), Lists());

        Assert.Equal([1], judgement.Retired);
        Assert.Empty(judgement.Retake);
    }

    [Fact]
    public void A_partition_that_became_pending_after_the_send_is_to_be_taken_back_when_the_answer_lists_it_at_its_pending_epoch()
    {
        Gain(1, epoch: 5);
        var sent = Heartbeat(at: 100);
        LateTakeLeavesPending(2, epoch: 3);     // the take landed in the store before the heartbeat read it

        var judgement = Judged(sent, Lists((1, 5), (2, 3)));

        Assert.Equal([2], judgement.Retake);
        Assert.Empty(judgement.Retired);
    }

    [Fact]
    public void A_partition_that_became_pending_after_the_send_stays_pending_when_the_answer_omits_it()
    {
        Gain(1, epoch: 5);
        var sent = Heartbeat(at: 100);
        LateTakeLeavesPending(2, epoch: 3);

        var judgement = Judged(sent, Lists((1, 5)));

        Assert.Empty(judgement.Retired);
        Assert.Empty(judgement.Retake);
    }

    [Fact]
    public void A_partition_pending_at_a_newer_epoch_than_at_the_send_stays_pending_when_the_answer_lists_the_older_epoch()
    {
        LateTakeLeavesPending(1, epoch: 5);
        var sent = Heartbeat(at: 100);
        LateTakeLeavesPending(1, epoch: 6);     // its retake was answered late again

        var judgement = Judged(sent, Lists((1, 5)));

        Assert.Empty(judgement.Retired);
        Assert.Empty(judgement.Retake);
    }

    // ---- the judgement: rows to release ----

    [Fact]
    public void A_listed_row_the_worker_does_not_hold_at_that_epoch_is_released_at_the_listed_epoch()
    {
        Gain(1, epoch: 5);
        Gain(2, epoch: 3);
        Gain(4, epoch: 8);

        var judgement = Judged(Heartbeat(at: 100), Lists((1, 5), (2, 4), (3, 9), (4, 8), (6, 2)));

        Assert.Equal([new PartitionFence(2, 4, 0), new(3, 9, 0), new(6, 2, 0)], judgement.Release);
    }

    [Fact]
    public void A_retired_partition_that_is_listed_at_another_epoch_is_released_at_the_listed_epoch()
    {
        LateTakeLeavesPending(1, epoch: 5);

        var judgement = Judged(Heartbeat(at: 100), Lists((1, 6)));

        Assert.Equal([1], judgement.Retired);
        Assert.Equal([new PartitionFence(1, 6, 0)], judgement.Release);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void No_row_is_released_when_a_take_ran_between_the_send_and_the_judgement(
        bool takingAtTheSend, bool takingNow, bool takeStartedSince)
    {
        // In the Worker a take in flight is also a take started. The second case leaves the count alone to show
        // that the flag decides by itself.
        Gain(1, epoch: 5);
        LateTakeLeavesPending(2, epoch: 3);
        _taking = takingAtTheSend;
        var sent = Heartbeat(at: 100);
        _taking = takingNow;
        if (takeStartedSince) _takesStarted++;

        var judgement = Judged(sent, Lists((2, 3), (7, 4)));

        Assert.Empty(judgement.Release);
        Assert.Equal([2], judgement.Retake);        // the rest of the judgement does not depend on takes
        Assert.Equal([1], judgement.Lost);
    }

    // ---- the judgement: partitions lost ----

    [Fact]
    public void A_partition_held_since_the_send_that_the_answer_omits_is_lost()
    {
        Gain(1, epoch: 5);
        Gain(2, epoch: 3);
        Gain(4, epoch: 8);

        var judgement = Judged(Heartbeat(at: 100), Lists((2, 3)));

        Assert.Equal([1, 4], judgement.Lost.Order());
        Assert.Empty(judgement.Release);
    }

    [Fact]
    public void A_partition_held_since_the_send_that_the_answer_lists_at_another_epoch_is_lost_and_its_row_released()
    {
        Gain(1, epoch: 5);

        var judgement = Judged(Heartbeat(at: 100), Lists((1, 6)));

        Assert.Equal([1], judgement.Lost);
        Assert.Equal([new PartitionFence(1, 6, 0)], judgement.Release);
    }

    [Fact]
    public void A_partition_handed_over_since_the_send_is_not_lost()
    {
        Gain(1, epoch: 5);
        Gain(2, epoch: 3);
        var sent = Heartbeat(at: 100);
        QuietHandOver(1);

        var judgement = Judged(sent, Lists((2, 3)));

        Assert.Empty(judgement.Lost);
    }

    [Fact]
    public void A_partition_gained_again_since_the_send_is_not_lost_by_an_answer_from_before()
    {
        Gain(1, epoch: 5);
        Gain(2, epoch: 3);
        var sent = Heartbeat(at: 100);
        QuietHandOver(1);
        Gain(1, epoch: 6);

        var judgement = Judged(sent, Lists((2, 3)));

        Assert.Empty(judgement.Lost);
    }

    [Fact]
    public void A_partition_gained_since_the_send_is_not_lost_by_an_answer_that_omits_it()
    {
        Gain(1, epoch: 5);
        var sent = Heartbeat(at: 100);
        Gain(2, epoch: 3);

        var judgement = Judged(sent, Lists((1, 5)));

        Assert.Empty(judgement.Lost);
    }

    [Fact]
    public void An_answer_names_its_losses_against_what_the_worker_holds_at_the_time_it_is_asked()
    {
        Gain(1, epoch: 5);
        Gain(2, epoch: 3);
        Arrives(Heartbeat(at: 100), Lists((2, 3)));
        var answer = _answers.Take()!;

        Assert.Equal([1], answer.Lost(_held));
        QuietHandOver(1);
        Assert.Empty(answer.Lost(_held));
    }

    // ---- the mutations the simulation must catch ----

    [Fact]
    public void With_the_keep_unheld_rows_mutation_no_row_is_released_and_the_rest_is_judged_as_without_it()
    {
        Gain(1, epoch: 5);
        LateTakeLeavesPending(2, epoch: 3);

        var judgement = Judged(Heartbeat(at: 100), Lists((2, 3), (7, 4)), Flaw.KeepUnheldRows);

        Assert.Empty(judgement.Release);
        Assert.Equal([2], judgement.Retake);
        Assert.Equal([1], judgement.Lost);
    }

    [Fact]
    public void With_the_release_during_take_mutation_rows_are_released_although_a_take_is_in_flight()
    {
        Gain(1, epoch: 5);
        var sent = Heartbeat(at: 100);
        TakeBegins();

        var judgement = Judged(sent, Lists((7, 4)), Flaw.ReleaseDuringTake);

        Assert.Equal([new PartitionFence(7, 4, 0)], judgement.Release);
        Assert.Equal([1], judgement.Lost);
    }

    [Fact]
    public void With_the_heartbeat_ignores_answer_mutation_no_partition_is_lost_and_the_rest_is_judged_as_without_it()
    {
        Gain(1, epoch: 5);
        LateTakeLeavesPending(2, epoch: 3);

        var judgement = Judged(Heartbeat(at: 100), Lists((2, 3), (7, 4)), Flaw.HeartbeatIgnoresAnswer);

        Assert.Empty(judgement.Lost);
        Assert.Equal([2], judgement.Retake);
        Assert.Equal([new PartitionFence(7, 4, 0)], judgement.Release);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Other_mutations_leave_the_judgement_as_it_is(bool taking)
    {
        Gain(1, epoch: 5);
        var sent = Heartbeat(at: 100);
        if (taking) TakeBegins();

        var judgement = Judged(sent, Lists((7, 4)), ~(Flaw.KeepUnheldRows | Flaw.ReleaseDuringTake | Flaw.HeartbeatIgnoresAnswer));

        Assert.Equal(taking ? [] : [new PartitionFence(7, 4, 0)], judgement.Release);
        Assert.Equal([1], judgement.Lost);
    }

    // ---- as the Worker does it ----

    /// <summary>What Worker.BeforeHeartbeat records.</summary>
    private HeartbeatSent Heartbeat(long at) =>
        new(at, Generation: 1, [.. _held.Select(held => new PartitionFence(held.Key, held.Value.Epoch, held.Value.Position))], _takesStarted, _taking,
            _pending.Count == 0 ? null : new Dictionary<int, long>(_pending));

    /// <summary>A heartbeat's answer: the rows the store has for this process, in ascending partition.</summary>
    private static NodeBeat Lists(params (int Partition, long Epoch)[] rows) =>
        new([.. rows.Select(row => new OwnedEpoch(row.Partition, row.Epoch))], Now: 0, new ClusterView(Nodes: 1, Free: [], Now: 0));

    private void Arrives(HeartbeatSent sent, NodeBeat answer) =>
        _answers.Arrived(sent, answer, sibling: null, _held, anyPending: _pending.Count > 0);

    /// <summary>The answer arrives, and the next pass takes and judges it.</summary>
    private HeartbeatJudgement Judged(HeartbeatSent sent, NodeBeat answer, Flaw flaws = Flaw.None)
    {
        Arrives(sent, answer);
        return _answers.Take()!.Judge(_pending, _held, _taking, _takesStarted, flaws);
    }

    private static IEnumerable<(int Partition, long Epoch)> Rows(HeartbeatAnswer answer) =>
        answer.Listed.Select(row => (row.Key, row.Value));

    private void Gain(int partition, long epoch)
    {
        _takesStarted++;
        _held[partition] = new(epoch, position: 0);
    }

    private void QuietHandOver(int partition) => _held.Remove(partition);

    private void TakeBegins()
    {
        _taking = true;
        _takesStarted++;
    }

    private void LateTakeLeavesPending(int partition, long epoch)
    {
        _takesStarted++;
        _pending[partition] = epoch;
    }
}
