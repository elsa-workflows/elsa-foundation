using System.Threading.Tasks.Sources;
using Elsa.Actors.Addressing;
using Elsa.Actors.Storage;
using Elsa.Workflows.Engine.Commit;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Partitions;
using Elsa.Workflows.Engine.Persistence.InMemory.Testing;
using Xunit;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Core;
using WorkflowContributions = Elsa.Workflows.Engine.Actors.WorkflowContributions;

namespace Elsa.Workflows.Engine.Tests.Durable;

public sealed partial class ActorContributionTests
{
    private static readonly Contract.ActorValueRecord Omission = new(Contract.ActorRecordedValueKind.Input, "secret", "step",
        Contract.ActorRecordedValueStatus.Withheld, 0, null, null);

    [Fact]
    public async Task Only_the_selected_actor_gets_its_declared_sink()
    {
        var plain = new Actor("counter", turn => Assert.IsNotAssignableFrom<ActorCore.IActorContributionSink>(turn));
        var contributing = new Contributor(turn => Assert.IsAssignableFrom<ActorCore.IActorContributionSink>(turn));
        var adapter = new ActorAdapter(new Headers(), plain, auxiliaryActor: contributing, supported: WorkflowContributions.Supported);
        Assert.Null((await Invoke(adapter, plain.Type)).Contributions);
        Assert.Null((await Invoke(adapter, contributing.Type)).Contributions);
    }

    [Fact]
    public async Task Values_are_staged_in_order_and_the_sink_cannot_change_a_finished_turn()
    {
        ActorCore.IActorContributionSink? previous = null;
        var actor = new Contributor(turn =>
        {
            var sink = Assert.IsAssignableFrom<ActorCore.IActorContributionSink>(turn);
            if (previous is not null) Assert.Throws<InvalidOperationException>(() => previous.Add(Omission));
            previous = sink;
            Assert.Throws<ArgumentNullException>(() => sink.Add<Contract.ActorValueRecord>(null!));
            Assert.Throws<InvalidOperationException>(() => sink.Add("undeclared"));
            Assert.Throws<InvalidOperationException>(() => sink.Add<object>(Omission));
            sink.Add(Omission);
            byte[] payload = [49];
            sink.Add(Omission with { Status = Contract.ActorRecordedValueStatus.Recorded, Size = 1, Payload = payload });
            payload[0] = 50;
        });
        var adapter = new ActorAdapter(new Headers(), actor, supported: WorkflowContributions.Supported);

        var first = await Invoke(adapter, actor.Type);
        Assert.Throws<InvalidOperationException>(() => previous!.Add(Omission));
        var second = await Invoke(adapter, actor.Type);
        foreach (var outcome in new[] { first, second })
        {
            Assert.NotNull(outcome.Row);
            var contributions = Assert.IsType<TurnContributions>(outcome.Contributions);
            Assert.Equal(actor.Type, contributions.ActorType);
            Assert.Collection(contributions.Entries,
                firstValue =>
                {
                    Assert.Equal(1, firstValue.Ordinal);
                    Assert.Equal(Omission, firstValue.Data);
                },
                secondValue =>
                {
                    Assert.Equal(2, secondValue.Ordinal);
                    Assert.Equal(new byte[] { 49 }, Assert.IsType<Contract.ActorValueRecord>(secondValue.Data).Payload);
                });
            var builder = new TurnCommitBuilder(adapter, Flaw.None);
            var turn = Assert.Single(builder.Build([outcome], _ => null, new Dictionary<InboxKey, Delivery>()));
            Assert.Same(contributions, turn.Contributions);
            Assert.True(contributions.Matches(turn));
            var row = Assert.IsType<InstanceRow>(turn.Row);
            Assert.False(contributions.Matches(turn with { Row = null }));
            Assert.False(contributions.Matches(turn with { Delete = true }));
            Assert.False(contributions.Matches(turn with { Row = row with { Model = "other" } }));
            Assert.False(contributions.Matches(turn with { Row = row with { Revision = row.Revision + 1 } }));
            Assert.False(contributions.Matches(turn with { Row = row with { Creation = row.Creation + 1 } }));
            Assert.False(contributions.Matches(turn with { Instance = "other", Row = row with { Id = "other" } }));
        }
    }

    [Fact]
    public void Interleaving_data_preserves_turn_order_and_one_based_ordinals_per_type()
    {
        var rules = new ContributionRules("recording", [typeof(Contract.ActorValueRecord), typeof(CounterSample)],
            ContributionRule.For<Contract.ActorValueRecord>(value => value), ContributionRule.For<CounterSample>(sample => sample));
        var buffer = new TurnContributions.Builder();
        var row = new InstanceRow("actor", "recording", "data", InstanceStatus.Running, "1", 1, null, Creation: 1);
        buffer.Add(rules, Omission);
        buffer.Add(rules, new CounterSample(1));
        buffer.Add(rules, Omission with { Key = "second" });
        buffer.Add(rules, new CounterSample(2));
        var contributions = buffer.Seal(row);

        Assert.Equal([1, 1, 2, 2], contributions.Entries.Select(item => item.Ordinal).ToArray());
        Assert.Collection(contributions.Entries,
            entry => Assert.Same(Omission, entry.Data),
            entry => Assert.Equal(new CounterSample(1), entry.Data),
            entry => Assert.Equal("second", Assert.IsType<Contract.ActorValueRecord>(entry.Data).Key),
            entry => Assert.Equal(new CounterSample(2), entry.Data));
        Assert.Throws<InvalidOperationException>(() => buffer.Add(rules, Omission));
        Assert.Throws<InvalidOperationException>(() => buffer.Seal(row));
        Assert.Equal(4, contributions.Entries.Length);
    }

    [Fact]
    public async Task A_provider_without_a_binding_cannot_drop_contributions()
    {
        var actor = new Contributor(turn => ((ActorCore.IActorContributionSink)turn).Add(Omission));
        var adapter = new ActorAdapter(new Headers(), actor, supported: WorkflowContributions.Supported);
        var outcome = await Invoke(adapter, actor.Type);
        var builder = new TurnCommitBuilder(adapter, Flaw.None);
        var turn = Assert.Single(builder.Build([outcome], _ => null, new Dictionary<InboxKey, Delivery>()));
        var batch = new CommitBatch(0, 1, 0, Defaults.Lease, false, [turn], [], []);

        var error = Assert.Throws<StoreException>(() => StoreBatchRules.Validate(batch));
        Assert.Equal(Failure.Definite, error.Failure);
        Assert.Contains("contribution", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    private sealed record CounterSample(int Value);

    [Fact]
    public async Task Completion_closes_the_sink_even_before_the_adapter_resumes()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var context = new HeldContinuation();
        ActorCore.IActorContributionSink? sink = null;
        var actor = new Contributor(turn => sink = (ActorCore.IActorContributionSink)turn, new ValueTask(completion.Task));
        var adapter = new ActorAdapter(new Headers(), actor, supported: WorkflowContributions.Supported);
        var worker = new Worker("owner", 0, new InMemoryStore(1, () => 1), adapter);
        await using var active = await new DurableHost([worker]).ActivateAsync(0);
        var previous = SynchronizationContext.Current;
        ValueTask<TurnOutcome> invocation;
        try
        {
            SynchronizationContext.SetSynchronizationContext(context);
            invocation = adapter.TurnAsync(Input(worker, actor.Type));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
        Assert.NotNull(sink);
        sink.Add(Omission);
        completion.SetResult();
        var resume = await context.Next.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var error = Record.Exception(() => sink.Add(Omission));
        resume();
        var outcome = await invocation;

        Assert.IsType<InvalidOperationException>(error);
        Assert.Single(outcome.Contributions!.Entries);
    }

    [Fact]
    public async Task A_completed_source_rejects_late_values_before_its_callback_and_during_consumption()
    {
        ActorCore.IActorContributionSink? sink = null;
        var source = new HeldSource(() => Assert.Throws<InvalidOperationException>(() => sink!.Add(Omission)));
        var actor = new Contributor(turn => sink = (ActorCore.IActorContributionSink)turn, new ValueTask(source, 0));
        var adapter = new ActorAdapter(new Headers(), actor, supported: WorkflowContributions.Supported);
        var worker = new Worker("owner", 0, new InMemoryStore(1, () => 1), adapter);
        await using var active = await new DurableHost([worker]).ActivateAsync(0);
        var invocation = adapter.TurnAsync(Input(worker, actor.Type));
        Assert.NotNull(sink);
        sink.Add(Omission);
        source.Completed = true;
        var error = Record.Exception(() => sink.Add(Omission));
        source.Resume();
        var outcome = await invocation;

        Assert.IsType<InvalidOperationException>(error);
        Assert.Single(outcome.Contributions!.Entries);
        Assert.Throws<InvalidOperationException>(() => sink.Add(Omission));
    }

    [Fact]
    public async Task Inline_completion_can_return_while_an_add_is_waiting_for_the_source()
    {
        ActorCore.IActorContributionSink? sink = null;
        var source = new HeldSource(() => { });
        var actor = new Contributor(turn => sink = (ActorCore.IActorContributionSink)turn, new ValueTask(source, 0));
        var adapter = new ActorAdapter(new Headers(), actor, supported: WorkflowContributions.Supported);
        var worker = new Worker("owner", 0, new InMemoryStore(1, () => 1), adapter);
        await using var active = await new DurableHost([worker]).ActivateAsync(0);
        var invocation = adapter.TurnAsync(Input(worker, actor.Type));
        Assert.NotNull(sink);

        // Model a source whose status read must wait until its inline completion callback returns.
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var released = new ManualResetEventSlim();
        source.Reading = () =>
        {
            reading.TrySetResult();
            if (!released.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("The completion callback waited for Add.");
        };
        var adding = Task.Run(() => Record.Exception(() => sink.Add(Omission)));
        await reading.Task.WaitAsync(TimeSpan.FromSeconds(10));
        source.Completed = true;
        try { source.Resume(); }
        finally { released.Set(); }

        Assert.IsType<InvalidOperationException>(await adding);
        Assert.Null((await invocation).Contributions);
    }

    private sealed class HeldSource(Action consuming) : IValueTaskSource
    {
        private Action? _resume;
        private bool _consumed;
        public bool Completed { get; set; }
        public Action? Reading { get; set; }
        public void Resume() => _resume!();

        public ValueTaskSourceStatus GetStatus(short token)
        {
            Assert.False(_consumed);
            Reading?.Invoke();
            return Completed ? ValueTaskSourceStatus.Succeeded : ValueTaskSourceStatus.Pending;
        }

        public void OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
        {
            Assert.Null(_resume);
            _resume = () => continuation(state);
        }

        public void GetResult(short token)
        {
            Assert.True(Completed);
            Assert.False(_consumed);
            _consumed = true;
            consuming();
        }
    }

    private sealed class HeldContinuation : SynchronizationContext
    {
        public TaskCompletionSource<Action> Next { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override void Post(SendOrPostCallback d, object? state)
        {
            if (!Next.TrySetResult(() => d(state))) base.Post(d, state);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Failure_or_cancellation_closes_the_sink(bool cancel)
    {
        ActorCore.IActorContributionSink? retained = null;
        Exception failure = cancel ? new OperationCanceledException() : new ApplicationException();
        var actor = new Contributor(turn =>
        {
            retained = Assert.IsAssignableFrom<ActorCore.IActorContributionSink>(turn);
            retained.Add(Omission);
            throw failure;
        });
        var adapter = new ActorAdapter(new Headers(), actor, supported: WorkflowContributions.Supported);
        Assert.Same(failure, await Record.ExceptionAsync(async () => await Invoke(adapter, actor.Type)));
        Assert.Throws<InvalidOperationException>(() => retained!.Add(Omission));
    }

    [Fact]
    public void Registration_rejects_empty_unknown_and_duplicate_declarations_for_either_actor()
    {
        var plain = new Actor("counter", _ => { });
        var value = typeof(Contract.ActorValueRecord);
        foreach (var types in new Type[][] { [], [typeof(string)], [value, value] })
        {
            var actor = new Contributor(_ => { }) { ContributionTypes = types };
            Assert.Throws<NotSupportedException>(() => new ActorAdapter(new Headers(), actor, supported: WorkflowContributions.Supported));
            Assert.Throws<NotSupportedException>(() => new ActorAdapter(new Headers(), plain, auxiliaryActor: actor,
                supported: WorkflowContributions.Supported));
            Assert.Throws<NotSupportedException>(() => new ActorAdapter(new InMemoryStore(1, () => 1), actor,
                supported: WorkflowContributions.Supported, mappings: InMemoryWorkflowContributions.Supported));
        }
    }

    private static async ValueTask<TurnOutcome> Invoke(ActorAdapter adapter, string type)
    {
        var worker = new Worker("owner", 0, new InMemoryStore(1, () => 1), adapter);
        await using var active = await new DurableHost([worker]).ActivateAsync(0);
        return await adapter.TurnAsync(Input(worker, type));
    }

    private static TurnInput Input(Worker worker, string type)
    {
        var spec = new StartSpec(type, "data", Creation: new(1, 0, "birth"));
        var creator = new Message("birth", InstanceRef.In(0, "test"), Kinds.Start, Start: spec, TargetCreation: 1);
        return new TurnInput(worker, new Slot(), creator.Target.Id, [new Delivery(creator, 1)], 0, spec, 1);
    }

    private sealed class Headers : IRootDispatchHeaders
    {
        public (string Tenant, string Reference) Creator(Message creator) => ("tenant", "ref");
        public FoundationDispatchHeader Checkpoint(InstanceRow row) => throw new NotSupportedException();
    }

    private sealed class Contributor(Action<ActorCore.IActorTurn> invoke, ValueTask completion = default) : Actor("recording", invoke, completion), ActorCore.IActorContributions
    {
        public IReadOnlyList<Type> ContributionTypes { get; init; } = [typeof(Contract.ActorValueRecord)];
    }

    private class Actor(string type, Action<ActorCore.IActorTurn> invoke, ValueTask completion = default) : ActorCore.IActorType
    {
        public string Type => type;
        public ValueTask TurnAsync(ActorCore.IActorTurn turn, CancellationToken cancellationToken)
        {
            invoke(turn);
            return completion;
        }

        public Func<bool>? Hold { get; init; }
        public Func<ActorCore.IJob, object?>? RunJob { get; init; }
        public bool Withholds(ActorCore.ActorHeader header) => Hold?.Invoke() ?? false;
        public long TerminalGrowth(ActorCore.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(ActorCore.ActorHeader header, string state, long now) => false;
        public ActorCore.RestorePlan RestoreWaits(ActorCore.ActorHeader header, string state) => throw new NotSupportedException();
        public ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken cancellationToken) =>
            RunJob is null ? throw new NotSupportedException() : ValueTask.FromResult(RunJob(job));
    }
}
