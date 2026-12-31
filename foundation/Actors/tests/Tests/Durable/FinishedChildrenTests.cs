using Elsa.Actors.Addressing;
using Elsa.Actors.Core;
using Elsa.Actors.Durable;
using Elsa.Actors.Partitions;
using Xunit;
using Kinds = Elsa.Actors.Core.Kinds;
using Message = Elsa.Actors.Durable.Message;

namespace Elsa.Actors.Tests.Durable;

/// <summary>An actor that starts children and waits for them, such as a batch.</summary>
public sealed class FinishedChildrenTests
{
    private const string Tenant = "tenant";

    [Fact]
    public async Task An_actor_takes_all_children_that_have_finished_in_one_turn()
    {
        await using var family = await Family.StartAsync();

        await family.FinishChildrenAsync();

        Assert.Equal([family.Children], family.Parent.Turns);
        Assert.Null(family.Row.Children);
    }

    [Theory]
    [InlineData(100_000, 100_000, 100_000)]
    [InlineData(1_000, 100_000, 1_000)]
    public async Task A_large_result_reaches_the_parent_in_a_turn_of_its_own(params int[] sizes)
    {
        await using var family = await Family.StartAsync();
        foreach (var (child, size) in family.Children.Zip(sizes)) family.Parent.Outputs[child] = new string('x', size);

        await family.FinishChildrenAsync();

        Assert.Equal(family.Children.Select(child => new[] { child }), family.Parent.Turns);
        Assert.Null(family.Row.Children);
    }

    [Fact]
    public async Task A_parent_that_ends_at_its_first_finished_child_has_settled_the_others()
    {
        await using var family = await Family.StartAsync();
        family.Parent.EndsAtFirstChild = true;

        await family.FinishChildrenAsync();

        Assert.Single(family.Parent.Turns);
        Assert.Equal(InstanceStatus.Finished, family.Row.Status);
        Assert.Null(family.Row.Children);
    }

    [Fact]
    public async Task Large_results_that_a_parent_holds_return_with_the_next_message()
    {
        await using var family = await Family.StartAsync();
        foreach (var child in family.Children) family.Parent.Outputs[child] = new string('x', 100_000);
        family.Parent.HoldsUntilTold = true;

        await family.FinishChildrenAsync();
        await family.TellParentAsync("continue");

        Assert.Equal(family.Children, family.Parent.Turns[^1]);
        Assert.Null(family.Row.Children);
    }

    [Fact]
    public async Task A_message_that_waits_for_the_children_returns_after_their_turn()
    {
        await using var family = await Family.StartAsync();
        await family.TellParentAsync("question");
        Assert.False(family.Parent.HasAnswered);

        await family.FinishChildrenAsync();

        Assert.Equal([family.Children], family.Parent.Turns);
        Assert.True(family.Parent.HasAnswered);
    }

    [Fact]
    public async Task A_child_that_its_parent_does_not_know_is_refused_without_the_others()
    {
        await using var family = await Family.StartAsync();
        var known = ChildRegistry.Read(family.Row.Children)[0];

        Assert.False(family.IsTakenAlone(known));
        Assert.True(family.IsTakenAlone(known with { Id = known.Id + "0" }));
    }

    private sealed class Family(InMemoryStore store, ParentOfThree parent, ActorAdapter adapter, IScopeActivation owner, string reference) : IAsyncDisposable
    {
        internal ParentOfThree Parent => parent;
        internal InstanceRow Row => store.ReadFoundationActor(Tenant, reference).Actor!.Row;
        internal string[] Children { get; private set; } = [];

        internal static async Task<Family> StartAsync()
        {
            var store = new InMemoryStore(1, () => 100);
            var parent = new ParentOfThree();
            var start = new Message("start", InstanceRef.In(0, "parent"), Kinds.Start, Start: new(parent.Type, "", "parent", Creation: new(1, 0, "parent")), TargetCreation: 1);
            var reference = store.AdmitFoundationStart(Tenant, start)!;
            var adapter = new ActorAdapter(store, parent);
            var worker = new Worker("host", 0, store, adapter, new() { Monotonic = () => 100 });
            var family = new Family(store, parent, adapter, (await new DurableHost([worker]).ActivateAsync(0))!, reference);
            await family.RunAsync();
            family.Children = [.. parent.Started];
            return family;
        }

        internal async Task FinishChildrenAsync()
        {
            foreach (var child in Children) Assert.True(store.AddFoundationMessage(Tenant, child, "finish-" + child, "finish"));
            await RunAsync();
        }

        internal Task TellParentAsync(string message)
        {
            Assert.True(store.AddFoundationMessage(Tenant, reference, message, message));
            return RunAsync();
        }

        internal bool IsTakenAlone(CreationAddress child)
        {
            var ended = new InstanceRow(child.Id, parent.Type, "", InstanceStatus.Finished, null!, Revision: 2, Row.Id, Creation: child.Creation, ParentCreation: Row.Creation);
            return adapter.SelectsAlone(parent.Type, Row, new Delivery(FoundationChildNotice.Create(ended, output: null, final: true), seq: 1));
        }

        private async Task RunAsync()
        {
            for (var pass = 0; pass < 10; pass++)
            {
                await owner.WokenAsync(null);
                await owner.RunAsync();
            }
        }

        public ValueTask DisposeAsync() => owner.DisposeAsync();
    }

    private sealed class ParentOfThree : Core.IActorType
    {
        internal List<string> Started { get; } = [];
        /// <summary>The children that each turn of the parent was told about.</summary>
        internal List<string[]> Turns { get; } = [];

        internal Dictionary<string, string> Outputs { get; } = [];
        internal bool EndsAtFirstChild { get; set; }
        /// <summary>Holds each finished child until a message "continue" arrives.</summary>
        internal bool HoldsUntilTold { get; set; }

        /// <summary>Whether the parent took the message "question", which it holds until a child has finished.</summary>
        internal bool HasAnswered { get; private set; }

        public string Type => "family";

        public ValueTask TurnAsync(IActorTurn turn, CancellationToken cancellationToken)
        {
            if (turn.Inbox is [{ Kind: Kinds.Start, Payload: "parent" }])
                for (var child = 0; child < 3; child++) Started.Add(turn.Start(new(Type, "", "child")).Id);
            else if (turn.Inbox is [{ Kind: "finish" }]) turn.End(ActorStatus.Finished, Outputs.GetValueOrDefault(turn.Header.Ref.Id));
            else if (turn.Inbox is [{ Kind: "question" } question])
            {
                if (Turns.Count == 0) turn.Hold(question);
                else HasAnswered = true;
            }
            else if (turn.Header.Parent is null) TakeChildren(turn);
            return default;
        }

        private void TakeChildren(IActorTurn turn)
        {
            var children = turn.Inbox.Where(message => message.Kind == Kinds.ChildFinished).ToList();
            Turns.Add([.. children.Select(message => message.Sender!.Value.Id)]);
            if (HoldsUntilTold && children.Count == turn.Inbox.Count) children.ForEach(turn.Hold);
            else if (EndsAtFirstChild) turn.End(ActorStatus.Finished);
        }

        public bool Withholds(ActorHeader header) => false;
        public ValueTask<object?> ExecuteJobAsync(Core.IJob job, CancellationToken cancellationToken) => throw new NotSupportedException();
        public RestorePlan RestoreWaits(ActorHeader header, string state) => new([], [], []);
        public long TerminalGrowth(ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(ActorHeader header, string state, long now) => false;
    }
}
