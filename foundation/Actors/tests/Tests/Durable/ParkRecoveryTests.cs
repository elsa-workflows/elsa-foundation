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

/// <summary>What the owner of a parked actor decides when an operator asks to let it run again.</summary>
public sealed class ParkRecoveryTests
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
        Assert.Equal(OperatorRefusal.Plan,
            Decide(Facts with { Timers = [] }, ParkRecoveryMode.Resume, new TimerSpec("~" + new string('A', 64), "remind", null, Due: 500)).OperatorRefusal);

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

    private static TurnOutcome Decide(FoundationRootParkFacts facts, ParkRecoveryMode mode, params TimerSpec[] timers) =>
        new ActorAdapter(new Headers(), new Order(timers), new FoundationSelfIssuer(Handle)).RecoverRootPark(Parked, new Delivery(Asked(facts, mode), 1));

    private static string Handle(string name) => "~" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)));

    private static void AssertRefused(FoundationRootParkFacts facts, OperatorRefusal reason)
    {
        var outcome = Decide(facts, ParkRecoveryMode.Retry);

        Assert.Equal(reason, outcome.OperatorRefusal);
        Assert.Null(outcome.Command);
        Assert.Equal(InstanceStatus.Faulted, outcome.Row!.Status);
    }

    private static RecoverParkedActor Recovered(TurnOutcome outcome) => Assert.IsType<RecoverParkedActor>(outcome.Command);

    private static TurnCommit Turn(RecoverParkedActor command) =>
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

    /// <summary>An actor that waits for <paramref name="timers"/>.</summary>
    private sealed class Order(IReadOnlyList<TimerSpec> timers) : IActorType
    {
        public string Type => "order";
        public bool Withholds(ActorHeader header) => false;
        public ValueTask TurnAsync(IActorTurn turn, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<object?> ExecuteJobAsync(IJob job, CancellationToken cancellationToken) => throw new NotSupportedException();
        public RestorePlan RestoreWaits(ActorHeader header, string state) => new(timers, [], []);
        public long TerminalGrowth(ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(ActorHeader header, string state, long now) => false;
    }
}
