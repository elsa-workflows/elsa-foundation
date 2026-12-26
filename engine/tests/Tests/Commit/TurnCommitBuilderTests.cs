using Elsa.Workflows.Engine.Commit;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Partitions;
using Xunit;

namespace Elsa.Workflows.Engine.Tests.Commit;

public sealed class TurnCommitBuilderTests
{
    private const string Workflow = "orders/1";
    private readonly Dictionary<InboxKey, Delivery> _held = [];

    [Fact]
    public void A_consumed_row_is_deleted_and_a_consumed_message_that_was_never_written_is_not_named()
    {
        var row = Row("paid");
        var inMemory = InMemory("shipped");
        var turn = new TurnOutcome(Workflow) { Consumed = [row, inMemory] };

        var commit = Build(turn);

        Assert.Equal([row.Message.InboxKey], commit.Consumed);
        Assert.Empty(commit.Done);
    }

    [Fact]
    public void A_consumed_row_that_must_stay_for_a_while_is_marked_done_instead_of_deleted()
    {
        var kept = Row("paid", message => message with { KeepUntil = 60_000 });
        var turn = new TurnOutcome(Workflow) { Consumed = [kept] };

        var commit = Build(turn);

        Assert.Empty(commit.Consumed);
        Assert.Equal([kept.Message.InboxKey], commit.Done);
    }

    [Fact]
    public void A_cancelled_message_is_deleted_only_if_it_is_a_row()
    {
        var written = Row("timer-1");
        var inMemory = InMemory("timer-2");
        var unknown = new InboxKey("timer-3");     // not held here: it may be a row that a poll has not read yet
        var turn = new TurnOutcome(Workflow) { Cancelled = [written.Message.InboxKey, inMemory.Message.InboxKey, unknown] };

        var commit = Build(turn);

        Assert.Equal([written.Message.InboxKey, unknown], commit.Consumed);
    }

    [Fact]
    public void A_message_the_turn_keeps_in_memory_is_not_written()
    {
        var written = Send("invoice");
        var inMemory = Send("short-timer");
        var turn = new TurnOutcome(Workflow) { Sent = [written, inMemory], Volatile = [inMemory.InboxKey] };

        var commit = Build(turn);

        Assert.Equal([written], commit.Sent);
    }

    [Fact]
    public void A_row_the_turn_handed_back_is_recorded_as_held()
    {
        var row = Row("approval");
        var inMemory = InMemory("reminder");
        var turn = new TurnOutcome(Workflow) { Held = [row, inMemory] };

        var commit = Build(turn);

        Assert.Equal([row.Message.InboxKey], commit.Held);
        Assert.Empty(commit.Consumed);
    }

    [Fact]
    public void A_turn_that_parks_its_workflow_keeps_the_rows_it_consumed_for_that_workflow_and_says_why()
    {
        var parked = Stored(creation: 3);
        var input = Row("paid", message => message with { TargetCreation = 3 });
        var forAnEarlierRun = Row("late", message => message with { TargetCreation = 2 });
        var turn = new TurnOutcome(Workflow) { Row = parked, Consumed = [input, forAnEarlierRun], FoundationKeep = ParkKeepReason.Consumed };

        var commit = Build(turn);

        Assert.Equal([input.Message.InboxKey], commit.Done);
        Assert.Equal([forAnEarlierRun.Message.InboxKey], commit.Consumed);
        Assert.Equal(ParkKeepReason.Consumed, Assert.Single(commit.FoundationKept!).Value);
    }

    [Fact]
    public void A_single_input_that_revisits_held_messages_releases_the_held_rows_that_came_before_it()
    {
        var slot = new Slot();
        var before = Held(slot, "question-1", seq: 1);
        var stimulus = Row("answer", seq: 2);
        Held(slot, "question-2", seq: 3);
        var turn = new TurnOutcome(Workflow) { Row = Stored(), Slot = slot, Consumed = [stimulus] };

        var commit = Build(turn, new RevisitingType());

        Assert.Equal([before.Message.InboxKey], commit.FoundationReleasedHolds);
    }

    [Fact]
    public void A_held_row_that_another_turn_of_the_batch_deletes_is_not_released_as_well()
    {
        var slot = new Slot();
        var removedElsewhere = Held(slot, "question-1", seq: 1);
        var released = Held(slot, "question-2", seq: 2);
        var revisiting = new TurnOutcome(Workflow) { Row = Stored(), Slot = slot, Consumed = [Row("answer", seq: 3)] };
        var deleting = new TurnOutcome("orders/2") { Consumed = [removedElsewhere] };

        var commits = new TurnCommitBuilder(new RevisitingType(), Flaw.None).Build([revisiting, deleting], _ => null, _held);

        Assert.Equal([released.Message.InboxKey], commits[0].FoundationReleasedHolds);
    }

    [Fact]
    public void There_is_one_commit_per_turn_in_the_order_given()
    {
        var commits = new TurnCommitBuilder(new PlainType(), Flaw.None)
            .Build([new TurnOutcome("orders/2"), new TurnOutcome("orders/1")], _ => null, _held);

        Assert.Equal(["orders/2", "orders/1"], commits.Select(commit => commit.Instance));
    }

    [Fact]
    public void A_start_handed_over_in_memory_whose_first_turn_parks_writes_its_start_message_as_a_failed_input()
    {
        var start = Send("start");
        var witness = new InlineRootCreatorWitness(new object(), start, () => TimeSpan.FromSeconds(5));
        var creator = new Delivery(start, 1);
        var turn = new TurnOutcome(Workflow) { Slot = new Slot(), Consumed = [creator], OpensPark = true };

        var commit = Assert.Single(new TurnCommitBuilder(new PlainType(), Flaw.None).Build([turn], _ => witness, _held));

        Assert.Same(witness, commit.RootCreator);
        Assert.Null(commit.FoundationInlinePark!.Checkpoint);
        Assert.Equal([new InlineParkInput(start, Failed: true)], commit.FoundationInlinePark.Inputs);
    }

    private TurnCommit Build(TurnOutcome turn, IActorType? type = null) =>
        Assert.Single(new TurnCommitBuilder(type ?? new PlainType(), Flaw.None).Build([turn], _ => null, _held));

    private static Message Send(string id) => new(id, new InstanceRef(Workflow), "note");

    private static InstanceRow Stored(long creation = 0) =>
        new(Workflow, "order", "order-v1", InstanceStatus.Running, "{}", Revision: 1, Parent: null, Creation: creation);

    /// <summary>A message that is a row in the inbox table and that the worker holds.</summary>
    private Delivery Row(string id, Func<Message, Message>? change = null, long seq = 1) => Hold(id, durable: true, change, seq);

    /// <summary>A message that the worker holds in memory and has not written.</summary>
    private Delivery InMemory(string id) => Hold(id, durable: false, null, 1);

    /// <summary>A row that an earlier turn handed back and that waits in the workflow's inbox.</summary>
    private Delivery Held(Slot slot, string id, long seq)
    {
        var delivery = Row(id, seq: seq);
        delivery.Held = true;
        slot.Inbox.Add(delivery);
        return delivery;
    }

    private Delivery Hold(string id, bool durable, Func<Message, Message>? change, long seq)
    {
        var message = Send(id);
        var delivery = new Delivery(change?.Invoke(message) ?? message, seq) { Durable = durable };
        _held[delivery.Message.InboxKey] = delivery;
        return delivery;
    }

    private class PlainType : IActorType
    {
        public bool Withholds(InstanceRow row, ITurnServices services) => false;
        public TurnOutcome? Command(TurnInput input) => null;
        public ValueTask<TurnOutcome> TurnAsync(TurnInput input) => throw new NotSupportedException();
        public TurnOutcome Park(InstanceRow? row, string actor, IReadOnlyList<Delivery> taken, StartSpec? spec, string error) => throw new NotSupportedException();
        public ValueTask<object?> ExecuteJobAsync(string model, IJob job, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    /// <summary>A type whose every input makes the workflow look again at the messages it handed back.</summary>
    private sealed class RevisitingType : PlainType, IActorType
    {
        public bool SupportsFoundationOperator(InstanceRow? row) => true;
        public bool RevisitsHeld(string? model, InstanceRow row, Delivery delivery) => true;
    }
}
