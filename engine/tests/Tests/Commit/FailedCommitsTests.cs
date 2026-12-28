using Elsa.Actors.Storage;
using Elsa.Workflows.Engine.Commit;
using Elsa.Workflows.Engine.Durable;
using Xunit;

namespace Elsa.Workflows.Engine.Tests.Commit;

public sealed class FailedCommitsTests
{
    private readonly FailedCommits _failures = new();

    [Fact]
    public void A_batch_that_the_store_rolled_back_because_its_time_had_passed_is_read_again()
    {
        Assert.Equal(CommitFailure.Expired, _failures.Judge(new StoreException(Failure.WindowExpired, "too late"), [Turn("orders/1")]));
    }

    [Fact]
    public void A_passing_fault_of_the_store_is_offered_again()
    {
        Assert.Equal(CommitFailure.Retry, _failures.Judge(new StoreException(Failure.Transient, "deadlock victim"), [Turn("orders/1")]));
    }

    [Fact]
    public void A_passing_fault_of_a_commit_without_turns_is_offered_again()
    {
        Assert.Equal(CommitFailure.Retry, _failures.Judge(new StoreException(Failure.Transient, "deadlock victim"), []));
    }

    [Fact]
    public void A_counted_step_whose_batch_was_rolled_back_because_its_time_had_passed_is_read_again_like_any_other()
    {
        var step = new TurnOutcome("orders/1") { FoundationCatchUpStep = new InboxKey("read-1") };

        Assert.Equal(CommitFailure.Expired, _failures.Judge(new StoreException(Failure.WindowExpired, "too late"), [step]));
    }

    [Fact]
    public void A_counted_step_of_an_event_catch_up_is_not_offered_again_after_a_passing_fault()
    {
        var step = new TurnOutcome("orders/1") { FoundationCatchUpStep = new InboxKey("read-1") };

        Assert.Equal(CommitFailure.Refused, _failures.Judge(new StoreException(Failure.Transient, "deadlock victim"), [step]));
    }

    [Fact]
    public void What_the_store_says_will_never_happen_is_refused()
    {
        Assert.Equal(CommitFailure.Refused, _failures.Judge(new StoreException(Failure.Definite, "value too long"), [Turn("orders/1")]));
    }

    [Fact]
    public void A_failure_whose_outcome_the_store_does_not_know_is_unknown()
    {
        Assert.Equal(CommitFailure.Unknown, _failures.Judge(new StoreException(Failure.Unknown, "connection lost"), [Turn("orders/1")]));
    }

    [Fact]
    public void Any_other_exception_leaves_the_outcome_unknown()
    {
        Assert.Equal(CommitFailure.Unknown, _failures.Judge(new IOException("connection lost"), [Turn("orders/1")]));
    }

    [Fact]
    public void A_row_whose_shape_the_store_refuses_for_the_first_time_is_read_again()
    {
        Assert.Equal(CommitFailure.Unknown, _failures.Judge(new StoreShapeRefusal("not this shape"), [Turn("orders/1")]));
    }

    [Fact]
    public void The_same_row_refused_again_at_the_same_revision_is_refused()
    {
        _failures.Judge(new StoreShapeRefusal("not this shape"), [Turn("orders/1"), Turn("orders/2")]);

        Assert.Equal(CommitFailure.Refused, _failures.Judge(new StoreShapeRefusal("not this shape"), [Turn("orders/3"), Turn("orders/2")]));
    }

    [Fact]
    public void A_row_stays_refused_however_often_it_is_offered_again()
    {
        _failures.Judge(new StoreShapeRefusal("not this shape"), [Turn("orders/1"), Turn("orders/2")]);
        _failures.Judge(new StoreShapeRefusal("not this shape"), [Turn("orders/1"), Turn("orders/2")]);

        // After the batch was refused, the worker offers each of its turns alone.
        Assert.Equal(CommitFailure.Refused, _failures.Judge(new StoreShapeRefusal("not this shape"), [Turn("orders/1")]));
        Assert.Equal(CommitFailure.Refused, _failures.Judge(new StoreShapeRefusal("not this shape"), [Turn("orders/2")]));
    }

    [Fact]
    public void A_refused_row_is_still_remembered_after_other_rows_were_refused()
    {
        _failures.Judge(new StoreShapeRefusal("not this shape"), [Turn("orders/1")]);
        _failures.Judge(new StoreShapeRefusal("not this shape"), [Turn("orders/2")]);
        _failures.Judge(new StoreShapeRefusal("not this shape"), [Turn("orders/3")]);

        Assert.Equal(CommitFailure.Refused, _failures.Judge(new StoreShapeRefusal("not this shape"), [Turn("orders/1")]));
    }

    [Fact]
    public void A_row_that_changed_since_its_shape_was_refused_is_read_again()
    {
        _failures.Judge(new StoreShapeRefusal("not this shape"), [Turn("orders/1", revision: 4)]);

        Assert.Equal(CommitFailure.Unknown, _failures.Judge(new StoreShapeRefusal("not this shape"), [Turn("orders/1", revision: 5)]));
    }

    [Fact]
    public void A_later_run_of_a_workflow_is_not_the_row_that_was_refused()
    {
        _failures.Judge(new StoreShapeRefusal("not this shape"), [Turn("orders/1", creation: 1)]);

        Assert.Equal(CommitFailure.Unknown, _failures.Judge(new StoreShapeRefusal("not this shape"), [Turn("orders/1", creation: 2)]));
    }

    [Fact]
    public void A_turn_that_writes_no_row_is_not_remembered_as_refused()
    {
        var withoutRow = new TurnOutcome("orders/1");
        _failures.Judge(new StoreShapeRefusal("not this shape"), [withoutRow]);

        Assert.Equal(CommitFailure.Unknown, _failures.Judge(new StoreShapeRefusal("not this shape"), [withoutRow]));
    }

    [Fact]
    public void A_failure_that_is_not_a_refused_shape_does_not_count_as_a_first_refusal_of_the_shape()
    {
        _failures.Judge(new IOException("connection lost"), [Turn("orders/1")]);

        Assert.Equal(CommitFailure.Unknown, _failures.Judge(new StoreShapeRefusal("not this shape"), [Turn("orders/1")]));
    }

    [Fact]
    public void The_memory_of_refused_rows_is_bounded_and_starts_again_when_it_is_full()
    {
        for (var number = 0; number <= 4097; number++)
            _failures.Judge(new StoreShapeRefusal("not this shape"), [Turn($"orders/{number}")]);

        Assert.Equal(CommitFailure.Unknown, _failures.Judge(new StoreShapeRefusal("not this shape"), [Turn("orders/0")]));
    }

    [Theory]
    [InlineData(Failure.Transient, true)]
    [InlineData(Failure.Definite, true)]
    [InlineData(Failure.WindowExpired, true)]
    [InlineData(Failure.Unknown, false)]
    public void The_store_has_answered_unless_it_says_that_it_does_not_know(Failure failure, bool answered)
    {
        Assert.Equal(answered, FailedCommits.Answered(new StoreException(failure, "store")));
    }

    [Fact]
    public void A_refused_shape_is_an_answer_and_any_other_exception_is_not()
    {
        Assert.True(FailedCommits.Answered(new StoreShapeRefusal("not this shape")));
        Assert.False(FailedCommits.Answered(new IOException("connection lost")));
    }

    private static TurnOutcome Turn(string workflow, long creation = 1, long revision = 4) => new(workflow)
    {
        Row = new InstanceRow(workflow, "order", "order-v1", InstanceStatus.Running, "{}", revision, Parent: null, Creation: creation)
    };
}
