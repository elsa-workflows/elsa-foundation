using Elsa.Actors.Core;
using Elsa.Actors.Durable;
using Elsa.Actors.Storage;
using Xunit;
using IActorType = Elsa.Actors.Core.IActorType;
using IJob = Elsa.Actors.Core.IJob;
using Kinds = Elsa.Actors.Durable.Kinds;
using Message = Elsa.Actors.Durable.Message;

namespace Elsa.Actors.Tests.Durable;

/// <summary>Which messages an actor still takes while it is suspended or its type withholds its messages. These overtake the messages that wait.</summary>
public sealed class CommandsOnlyTests
{
    private const string Workflow = "0/order-1";
    private static readonly InstanceRow Running = new(Workflow, "order", "order-v1", InstanceStatus.Running, "{}", Revision: 9, Parent: null, Creation: 1)
    {
        FoundationDispatchHeader = new("tenant", "run-1", new("{}", new Dictionary<string, string>()))
    };
    private static readonly Message OperatorTerminate = new Message("terminate", new(Workflow), Kinds.Terminate, TargetCreation: 1, KeepUntil: 1_000)
        { Operator = new(Selection: null), StorageId = "terminate" }.WithInboxScope(InboxKey.OccurrenceScope);
    private static readonly Message ParentTerminate = new("terminate", new(Workflow), Kinds.Terminate, TargetCreation: 1) { FoundationRootChildInput = true };
    private static readonly Message Note = new("note", new(Workflow), "note", TargetCreation: 1) { FoundationRootChildInput = true };

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void An_operator_and_the_parent_can_end_an_actor_that_takes_no_other_message(bool suspended, bool withholds)
    {
        var row = Running with { Suspended = suspended };

        Assert.True(Owner(withholds).TakesAsOnlyCommand(row, OperatorTerminate));
        Assert.True(Owner(withholds).TakesAsOnlyCommand(row, ParentTerminate));
        Assert.False(Owner(withholds).TakesAsOnlyCommand(row, Note));
    }

    [Fact]
    public void A_command_waits_its_turn_when_the_actor_takes_every_message() =>
        Assert.False(Owner(withholds: false).TakesAsOnlyCommand(Running, ParentTerminate));

    private static ActorAdapter Owner(bool withholds) => new(new Headers(), new Order(withholds));

    private sealed class Headers : IRootDispatchHeaders
    {
        public (string Tenant, string Reference) Creator(Message creator) => throw new NotSupportedException();
        public FoundationDispatchHeader Checkpoint(InstanceRow row) => throw new NotSupportedException();
    }

    private sealed class Order(bool withholds) : IActorType
    {
        public string Type => "order";
        public bool Withholds(ActorHeader header) => withholds;
        public ValueTask TurnAsync(IActorTurn turn, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<object?> ExecuteJobAsync(IJob job, CancellationToken cancellationToken) => throw new NotSupportedException();
        public RestorePlan RestoreWaits(ActorHeader header, string state) => throw new NotSupportedException();
        public long TerminalGrowth(ActorHeader header, string state) => throw new NotSupportedException();
        public bool ProtectsDeletion(ActorHeader header, string state, long now) => throw new NotSupportedException();
    }
}
