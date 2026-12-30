using System.Security.Cryptography;
using System.Text;
using Elsa.Actors.Addressing;
using Elsa.Actors.Core;
using Elsa.Actors.Durable;
using Elsa.Actors.Storage;
using Xunit;
using IActorType = Elsa.Actors.Core.IActorType;
using IJob = Elsa.Actors.Core.IJob;
using Kinds = Elsa.Actors.Durable.Kinds;
using Message = Elsa.Actors.Durable.Message;

namespace Elsa.Actors.Tests.Durable;

/// <summary>What the owner of a parked actor decides about an operator's command.</summary>
public sealed class ParkedActorDecisionTests
{
    private const string Workflow = "0/order-1";
    private static readonly FoundationParkMark Mark = new(Revision: 7, At: 100);
    private static readonly FoundationFailedParkDelivery FailedInput = new("failed-input", InboxKey.OccurrenceScope, "proof", null, null, null);
    private static readonly FoundationRootParkFacts Facts = new(Mark, Revision: 9, new(Rows: 2, Bytes: 20, Fits: true))
    {
        Consumed = 1, FailedInput = FailedInput
    };
    private static readonly InstanceRow Parked = new(Workflow, "order", "order-v1", InstanceStatus.Faulted, "{}", Revision: 9, Parent: null, Fault: "boom", Creation: 1)
    {
        FoundationDispatchHeader = new("tenant", "run-1", new("{}", new Dictionary<string, string>()))
    };

    [Fact]
    public void A_retry_delivers_the_message_again_on_which_the_actor_failed()
    {
        var command = Recovered(Decide(Facts, ParkRecoveryMode.Retry));

        Assert.Equal(9, command.Revision);
        Assert.Same(FailedInput, command.Retried);
        Assert.Null(command.Skipped);
    }

    [Fact]
    public void A_resume_skips_the_message_on_which_the_actor_failed()
    {
        var command = Recovered(Decide(Facts, ParkRecoveryMode.Resume));

        Assert.Null(command.Retried);
        Assert.Same(FailedInput, command.Skipped);
    }

    [Fact]
    public void A_recovered_actor_runs_again_from_the_state_before_it_failed()
    {
        var next = Decide(Facts, ParkRecoveryMode.Resume).Row;

        Assert.Equal(Parked with { Status = InstanceStatus.Running, Fault = null, Revision = 10 }, next);
    }

    [Fact]
    public void A_recovery_of_another_park_is_refused() =>
        AssertRefused(Facts with { Mark = new(Revision: 8, At: 200) }, OperatorRefusal.Selection);

    [Fact]
    public void A_recovery_is_refused_while_the_park_is_being_cleared() =>
        AssertRefused(Facts with { Clearing = "terminate-1" }, OperatorRefusal.Clearing);

    [Fact]
    public void A_retry_is_refused_when_the_actor_failed_on_another_message() =>
        AssertRefused(Facts with { FailedInput = FailedInput with { Proof = "other" } }, OperatorRefusal.FailedDelivery);

    [Fact]
    public void A_recovery_is_refused_when_one_commit_cannot_deliver_everything_again() =>
        AssertRefused(Facts with { Page = new(Rows: 2, Bytes: 20, Fits: false) }, OperatorRefusal.Page);

    [Fact]
    public void A_timer_that_the_actor_waits_for_is_set_again_when_its_message_is_gone()
    {
        var nonce = new string('A', 32);
        var timer = new TimerSpec("~" + nonce + FoundationSelfSend.TimerTag(Handle, CreationAddress.Origin(Workflow, 1), nonce), "remind", null, Due: 500);

        var command = Recovered(Decide(Facts with { Timers = [] }, ParkRecoveryMode.Resume, timer));

        Assert.Equal([new ParkTimerRecipe(timer.Id, "remind", null, 500)], command.Rearms);
    }

    [Fact]
    public void A_recovery_is_refused_when_the_actor_waits_for_a_timer_that_it_never_set() =>
        AssertRefused(OperatorRefusal.Plan,
            Decide(Facts with { Timers = [] }, ParkRecoveryMode.Resume, new TimerSpec("~" + new string('A', 64), "remind", null, Due: 500)));

    [Fact]
    public void A_recovery_covers_a_turn_that_settles_its_command_and_nothing_else()
    {
        var command = Recovered(Decide(Facts, ParkRecoveryMode.Resume));
        var turn = Turn(command);

        Assert.True(command.Covers(turn));
        Assert.False(command.Covers(turn with { Done = [] }));
        Assert.False(command.Covers(turn with { Consumed = [new("other")] }));
        Assert.False(command.Covers(turn with { Sent = [new("sent", new(Workflow), "note")] }));
        Assert.False(command.Covers(turn with { Held = [new("held")] }));
        Assert.False(command.Covers(turn with { FoundationRootPublications = [] }));
        Assert.False(command.Covers(turn with { Unsubscribe = true }));
    }

    [Theory]
    [InlineData(0, 1_000)]
    [InlineData(3, 8_000)]
    public void A_deletion_that_cannot_read_what_protects_the_actor_waits_twice_as_long_after_each_attempt(long failures, long delay)
    {
        var refused = Owner().RefuseUnreadableProtection(Parked, LastPage(failures));

        var command = Assert.IsType<RefuseOperatorCommand>(refused.Command);
        Assert.Equal(delay, command.RetryDelay);
        Assert.False(command.StopsClearing);
        Assert.Contains("unavailable", refused.Journal);
    }

    [Fact]
    public void A_deletion_gives_up_when_the_last_attempt_cannot_read_what_protects_the_actor()
    {
        var refused = Owner().RefuseUnreadableProtection(Parked, LastPage(FoundationRootParkFacts.MaxProtectionRefusals - 1));

        var command = Assert.IsType<RefuseOperatorCommand>(refused.Command);
        Assert.Null(command.RetryDelay);
        Assert.True(command.StopsClearing);
        Assert.Contains("clearing-stopped", refused.Journal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_refusal_on_a_running_actor_knows_whether_a_suspension_lets_only_commands_through(bool suspended)
    {
        var running = Parked with { Status = InstanceStatus.Running, Fault = null, Suspended = suspended };

        var refused = Owner().RefuseCommand(running, new Delivery(Asked(Facts, ParkRecoveryMode.Resume), 1), OperatorRefusal.Selection);

        Assert.Equal(suspended, Assert.IsType<RefuseOperatorCommand>(refused.Command).CommandsOnly);
    }

    [Fact]
    public void The_message_with_which_an_actor_goes_on_clearing_is_only_refused_with_a_next_attempt()
    {
        var message = LastPage(failures: 0).Message;
        var plain = new RefuseOperatorCommand(message, 9);
        var retried = new RefuseOperatorCommand(message, 9) { RetryDelay = 1_000 };

        Assert.False(plain.Covers(Turn(plain)));
        Assert.True(retried.Covers(Turn(retried)));
    }

    [Fact]
    public void A_terminate_ends_the_actor_when_one_commit_can_clear_all_it_keeps()
    {
        var ended = Owner().DecideOnParkedRoot(Parked with { Suspended = true }, Terminate(Facts), now: 0);

        var command = Assert.IsType<EndParkedActor>(ended.Command);
        Assert.Null(command.Page);
        Assert.False(command.StaysFailed);
        Assert.Equal((InstanceStatus.Cancelled, false), (ended.Row!.Status, ended.Row.Suspended));
    }

    [Fact]
    public void A_terminate_clears_the_first_page_when_the_actor_keeps_too_much_for_one_commit()
    {
        var page = Owner().DecideOnParkedRoot(Parked, Terminate(Facts with { Page = new(Rows: 2, Bytes: 20, Fits: false) }), now: 0);

        Assert.Equal(2, Assert.IsType<EndParkedActor>(page.Command).Page);
        Assert.Equal(Parked with { Revision = 10 }, page.Row);
    }

    [Fact]
    public void A_later_page_of_a_clearing_leaves_no_entry_in_the_history()
    {
        var next = LastPage(failures: 0).Message;
        next = next with { Operator = next.Operator! with { RootParkFacts = next.Operator!.RootParkFacts! with { Page = new(Rows: 2, Bytes: 20, Fits: false) } } };

        var page = Owner().DecideOnParkedRoot(Parked, new(next, 1), now: 0);

        Assert.Null(page.Journal);
        Assert.True(Assert.IsType<EndParkedActor>(page.Command).Covers(Turn((EndParkedActor)page.Command) with { Journal = null }));
    }

    [Fact]
    public void A_cleared_actor_that_is_protected_from_deletion_ends_as_failed()
    {
        var ended = Owner(new Order(protects: true)).DecideOnParkedRoot(Parked, LastPage(failures: 0), now: 0);

        Assert.True(Assert.IsType<EndParkedActor>(ended.Command).StaysFailed);
        Assert.Equal(InstanceStatus.Faulted, ended.Row!.Status);
    }

    [Fact]
    public void Only_the_end_of_an_actor_covers_messages_to_its_relatives()
    {
        var message = Terminate(Facts).Message;
        var (end, page) = (new EndParkedActor(message, 9), new EndParkedActor(message, 9) { Page = 2 });
        Message[] notices = [new("notice", new("0/parent-1"), Kinds.ChildFinished)];

        Assert.True(end.Covers(Turn(end) with { Unsubscribe = true, FoundationRootChildSends = notices }));
        Assert.False(end.Covers(Turn(end) with { Unsubscribe = true, Row = Parked with { Parent = "0/parent-1" } }));
        Assert.True(page.Covers(Turn(page)));
        Assert.False(page.Covers(Turn(page) with { FoundationRootChildSends = notices }));
    }

    [Fact]
    public void The_last_page_of_a_clearing_deletes_the_actor_at_the_revision_of_the_park()
    {
        var deleted = Owner().DecideOnParkedRoot(Parked, LastPage(failures: 0), now: 0);

        var command = Assert.IsType<DeleteActor>(deleted.Command);
        Assert.Equal(9, command.Revision);
        Assert.True(deleted.Row!.Retired);
    }

    [Fact]
    public void Only_ending_and_deleting_an_actor_without_a_parent_keeps_the_note_that_its_caller_got_no_response()
    {
        var noResponse = new RetainedRootResponse("caller", CapturedAt: 100, Present: false, Payload: null);
        var plain = new DeleteActor(LastPage(failures: 0).Message, 9);
        var ending = Terminate(Facts).Message;
        var both = new DeleteActor(ending with { Operator = ending.Operator! with { RootThenDelete = true } }, 9);

        Assert.True(plain.Covers(Deletion(plain)));
        Assert.False(plain.Covers(Deletion(plain) with { FoundationRetainedResponse = noResponse }));
        Assert.True(both.Covers(Deletion(both) with { FoundationRetainedResponse = noResponse }));
        Assert.False(both.Covers(Deletion(both) with { FoundationRetainedResponse = noResponse with { Present = true } }));
        Assert.False(both.Covers(Deletion(both) with { Row = Parked with { Retired = true, Parent = "0/parent-1" }, FoundationRetainedResponse = noResponse }));
    }

    private static TurnCommit Deletion(DeleteActor command) =>
        Turn(command) with { Row = Parked with { Retired = true }, Unsubscribe = true, Delete = true };

    private static ActorAdapter Owner(params TimerSpec[] timers) => Owner(new Order(timers));

    private static ActorAdapter Owner(Order order) => new(new Headers(), order, new FoundationSelfIssuer(Handle));

    private static Delivery Terminate(FoundationRootParkFacts facts) => new(new("terminate-1", new(Workflow), Kinds.Terminate, TargetCreation: 1)
    {
        Operator = new(Selection: null) { RootParkMark = Mark, RootParkWindow = 1_000, RootParkFacts = facts }
    }, 1);

    private static Delivery LastPage(long failures) => new(new("delete-1", new(Workflow), Kinds.Delete, TargetCreation: 1)
    {
        Operator = new(Selection: null)
        {
            RootParkMark = Mark, RootParkWindow = 1_000, RootParkClear = true,
            RootParkFacts = Facts with { Clearing = "delete-1", ProtectionRefusals = failures }
        }
    }, 1);

    private static TurnOutcome Decide(FoundationRootParkFacts facts, ParkRecoveryMode mode, params TimerSpec[] timers) =>
        Owner(timers).RecoverRootPark(Parked, new Delivery(Asked(facts, mode), 1));

    private static string Handle(string name) => "~" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)));

    private static void AssertRefused(FoundationRootParkFacts facts, OperatorRefusal reason) =>
        AssertRefused(reason, Decide(facts, ParkRecoveryMode.Retry));

    private static void AssertRefused(OperatorRefusal reason, TurnOutcome outcome)
    {
        Assert.Equal(reason.Entry("recover-1"), outcome.Journal);
        Assert.IsType<RefuseOperatorCommand>(outcome.Command);
        Assert.Equal(InstanceStatus.Faulted, outcome.Row!.Status);
    }

    private static RecoverParkedActor Recovered(TurnOutcome outcome) => Assert.IsType<RecoverParkedActor>(outcome.Command);

    private static TurnCommit Turn(OperatorDecision command) =>
        new(Workflow, Parked, 9, [], [command.Operator.InboxKey], [], [], [], "[]") { Command = command };

    private static Message Asked(FoundationRootParkFacts facts, ParkRecoveryMode mode) => new("recover-1", new(Workflow), Kinds.Recover, TargetCreation: 1)
    {
        Operator = new(Selection: null)
        {
            RecoverMode = mode, FailedDeliveryProof = mode == ParkRecoveryMode.Retry ? "proof" : null,
            RootParkMark = Mark, RootParkWindow = 1_000, RootParkFacts = facts
        }
    };

    private sealed class Headers : IRootDispatchHeaders
    {
        public (string Tenant, string Reference) Creator(Message creator) => throw new NotSupportedException();
        public FoundationDispatchHeader Checkpoint(InstanceRow row) => throw new NotSupportedException();
    }

    /// <summary>An actor that waits for <paramref name="timers"/>, and that nobody may delete when <paramref name="protects"/> is set.</summary>
    private sealed class Order(IReadOnlyList<TimerSpec>? timers = null, bool protects = false) : IActorType
    {
        public string Type => "order";
        public bool Withholds(ActorHeader header) => false;
        public ValueTask TurnAsync(IActorTurn turn, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<object?> ExecuteJobAsync(IJob job, CancellationToken cancellationToken) => throw new NotSupportedException();
        public RestorePlan RestoreWaits(ActorHeader header, string state) => new(timers ?? [], [], []);
        public long TerminalGrowth(ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(ActorHeader header, string state, long now) => protects;
    }
}
