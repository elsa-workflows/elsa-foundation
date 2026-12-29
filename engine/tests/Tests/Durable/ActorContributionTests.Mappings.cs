using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Core;
using Xunit;
using WorkflowContributions = Elsa.Workflows.Engine.Actors.WorkflowContributions;

namespace Elsa.Workflows.Engine.Tests.Durable;

public sealed partial class ActorContributionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void In_memory_owners_must_agree_on_the_declaration_for_each_key(bool contributes)
    {
        var store = new InMemoryStore(1, () => 1);
        var declaring = new Contributor(_ => { });
        var ordinary = new Actor(declaring.Type, _ => { });
        _ = new ActorAdapter(store, contributes ? declaring : ordinary, supported: WorkflowContributions.Supported);
        _ = new ActorAdapter(store, contributes ? declaring : ordinary, supported: WorkflowContributions.Supported);
        Assert.Throws<NotSupportedException>(() => new ActorAdapter(store, contributes ? ordinary : declaring,
            supported: WorkflowContributions.Supported));
        _ = new ActorAdapter(store, new Actor("counter", _ => { }));
    }

    [Fact]
    public void The_provider_needs_one_mapper_per_declared_actor_key_and_exact_data_type()
    {
        var plain = new Actor("counter", _ => { });
        var recording = new Contributor(_ => { });
        var mapper = new Mapper((_, _, _) => { });
        var binding = ContributionMapper.For<ActorValueRecord, string>(recording.Type, WorkflowRules, mapper);
        var unknown = ContributionMapper.For<ActorValueRecord, string>("Recording", WorkflowRules, mapper);
        var undeclared = ContributionMapper.For<ActorValueRecord, string>(plain.Type, WorkflowRules, mapper);

        Assert.Throws<NotSupportedException>(() => new ContributionBindings([recording], []));
        Assert.Throws<NotSupportedException>(() => new ContributionBindings([recording], [binding, binding]));
        Assert.Throws<NotSupportedException>(() => new ContributionBindings([recording], [binding, unknown]));
        Assert.Throws<NotSupportedException>(() => new ContributionBindings([recording, plain], [binding, undeclared]));
        Assert.Throws<ArgumentException>(() => new ContributionBindings([recording, recording], [binding]));
        var other = new Contributor(_ => { }) { ContributionTypes = [typeof(CounterSample)] };
        Assert.Throws<NotSupportedException>(() => new ContributionBindings([other], [binding]));
        var both = new Contributor(_ => { }) { ContributionTypes = [typeof(ActorValueRecord), typeof(CounterSample)] };
        Assert.Throws<NotSupportedException>(() => new ContributionBindings([both], [binding]));

        var bindings = new ContributionBindings([plain, recording], [binding]);
        Assert.True(bindings.Supports(Values(recording.Type)));
        Assert.False(bindings.Supports(Values(plain.Type)));
        Assert.False(new ContributionBindings([plain], []).Supports(Values(plain.Type)));
    }

    [Fact]
    public void Each_mapper_gets_the_fenced_coordinates_and_a_fresh_restricted_stager()
    {
        var actor = new Contributor(_ => { });
        IActorRowStager? previous = null;
        var mapper = new Mapper((data, context, rows) =>
        {
            if (previous is not null) Assert.Throws<InvalidOperationException>(() => previous.Stage("late"));
            previous = rows;
            Assert.Throws<InvalidOperationException>(() => rows.Stage(123));
            Assert.Throws<InvalidOperationException>(() => rows.Stage<object>("wrong generic type"));
            Assert.Throws<ArgumentNullException>(() => rows.Stage<string>(null!));
            Assert.Equal(new ActorContributionContext("tenant", "exact", 7, 1234, data.Key == "first" ? 1 : 2), context);
            rows.Stage(data.Key);
        });
        var bindings = new ContributionBindings([actor], [ContributionMapper.For<ActorValueRecord, string>(actor.Type, WorkflowRules, mapper)]);
        var rows = new List<object>();
        bindings.Stage(Values(actor.Type), "tenant", "exact", 7, 1234, rows.Add);
        Assert.Throws<InvalidOperationException>(() => previous!.Stage("late"));
        Assert.Equal(new object[] { "first", "second" }, rows);
    }

    [Fact]
    public void Another_thread_cannot_stage_rows_even_while_the_mapper_is_running()
    {
        var actor = new Contributor(_ => { });
        var mapper = new Mapper((data, _, rows) =>
        {
            Exception? rejected = null;
            var thread = new Thread(() => rejected = Record.Exception(() => rows.Stage("other thread")));
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
            Assert.IsType<InvalidOperationException>(rejected);
            rows.Stage(data.Key);
        });
        var bindings = new ContributionBindings([actor], [ContributionMapper.For<ActorValueRecord, string>(actor.Type, WorkflowRules, mapper)]);
        var staged = new List<object>();
        bindings.Stage(Values(actor.Type), "tenant", "ref", 7, 1234, staged.Add);
        Assert.Equal(new object[] { "first", "second" }, staged);
    }

    [Fact]
    public void A_failed_mapper_cannot_append_to_a_later_attempt()
    {
        var actor = new Contributor(_ => { });
        IActorRowStager? retained = null;
        var mapper = new Mapper((_, _, rows) =>
        {
            retained = rows;
            throw new FormatException();
        });
        var bindings = new ContributionBindings([actor], [ContributionMapper.For<ActorValueRecord, string>(actor.Type, WorkflowRules, mapper)]);
        var staged = new List<object>();
        Assert.Throws<FormatException>(() => bindings.Stage(Values(actor.Type), "tenant", "ref", 7, 1234, staged.Add));
        Assert.Throws<InvalidOperationException>(() => retained!.Stage("late"));
        Assert.Empty(staged);
    }

    private static TurnContributions Values(string actor)
    {
        var buffer = new TurnContributions.Builder();
        buffer.Add(WorkflowRules, Omission with { Key = "first" });
        buffer.Add(WorkflowRules, Omission with { Key = "second" });
        return buffer.Seal(new InstanceRow("id", actor, "data", InstanceStatus.Running, "1", 7, null, Creation: 1));
    }

    private sealed class Mapper(Action<ActorValueRecord, ActorContributionContext, IActorRowStager> map)
        : IActorContributionMapper<ActorValueRecord>
    {
        public void Map(ActorValueRecord data, ActorContributionContext context, IActorRowStager rows) => map(data, context, rows);
    }
}
