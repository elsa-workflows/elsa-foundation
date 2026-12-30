using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.InMemory.Testing;
using Xunit;

namespace Elsa.Workflows.Engine.Tests.Durable;

public sealed partial class ActorContributionTests
{
    private static readonly ContributionRules WorkflowRules = ContributionRules.For(new Contributor(_ => { })
    {
        ContributionTypes = [typeof(ActorValueRecord), typeof(WorkflowOutputProjection)]
    }, WorkflowContributions.Supported)!;

    [Fact]
    public void The_adapter_has_no_implicit_workflow_rules()
    {
        var actor = new Contributor(_ => { });
        var ordinary = new Actor("counter", _ => { });
        Assert.Throws<NotSupportedException>(() => new ActorAdapter(new Headers(), actor));
        Assert.Throws<NotSupportedException>(() => new ActorAdapter(new Headers(), ordinary, auxiliaryActor: actor));
        Assert.Throws<NotSupportedException>(() => new ActorAdapter(new InMemoryStore(1, () => 1), actor));
    }

    [Fact]
    public async Task The_adapter_uses_only_the_rules_supplied_by_its_host()
    {
        var actor = new Contributor(turn => ((Elsa.Actors.Core.IActorContributionSink)turn).Add(new CounterSample(5)))
        {
            ContributionTypes = [typeof(CounterSample)]
        };
        var rule = ContributionRule.For<CounterSample>(sample => sample with { Value = sample.Value + 1 });
        var adapter = new ActorAdapter(new Headers(), actor, supported: [rule]);

        var outcome = await Invoke(adapter, actor.Type);

        var entry = Assert.Single(Assert.IsType<TurnContributions>(outcome.Contributions).Entries);
        Assert.Equal(new CounterSample(6), Assert.IsType<CounterSample>(entry.Data));
        Assert.Same(rule.Id, entry.RuleId);
        Assert.Throws<NotSupportedException>(() => new ActorAdapter(new Headers(), actor, supported: [rule, rule]));
        Assert.Throws<NotSupportedException>(() => new ActorAdapter(new InMemoryStore(1, () => 1), actor, supported: [rule]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_fresh_in_memory_store_rejects_foreign_rules_for_its_mappers(bool terminal)
    {
        var rule = terminal
            ? ContributionRule.For<WorkflowOutputProjection>(output => output)
            : ContributionRule.For<ActorValueRecord>(value => value);
        var store = new InMemoryStore(1, () => 1);
        var actor = new Contributor(_ => { }) { ContributionTypes = [rule.Data] };

        Assert.Throws<NotSupportedException>(() => new ActorAdapter(store, actor,
            supported: [rule], mappings: InMemoryWorkflowContributions.Supported));
        _ = new ActorAdapter(store, actor, supported: WorkflowContributions.Supported, mappings: InMemoryWorkflowContributions.Supported);
    }

    [Fact]
    public void Registration_requires_one_snapshot_rule_for_each_declared_type()
    {
        var rule = ContributionRule.For<CounterSample>(sample => sample);
        Type[] types = [typeof(CounterSample)];
        Assert.Throws<NotSupportedException>(() => new ContributionRules("counter", types));
        Assert.Throws<NotSupportedException>(() => new ContributionRules("counter", types, rule, rule));
        Assert.Throws<ArgumentNullException>(() => ContributionRule.For<CounterSample>(null!));
        var rules = new ContributionRules("counter", types, rule, ContributionRule.For<string>(text => text));
        types[0] = typeof(string);
        Assert.True(rules.Accepts<CounterSample>());
        Assert.False(rules.Accepts<string>());
        Assert.Throws<InvalidOperationException>(() => rules.Capture("undeclared"));
        Assert.Throws<InvalidOperationException>(() => rules.Capture<object>(new CounterSample(1)));
    }

    [Fact]
    public void A_custom_snapshot_is_copied_before_staging_and_only_valid_data_consumes_an_ordinal()
    {
        var rules = new ContributionRules("counter", [typeof(byte[])],
            ContributionRule.For<byte[]>(bytes => bytes.Length == 0 ? null! : [.. bytes]));
        var buffer = new TurnContributions.Builder();
        Assert.Throws<InvalidOperationException>(() => buffer.Add(rules, Array.Empty<byte>()));
        Assert.False(buffer.RequiresCheckpoint);
        byte[] bytes = [1];
        buffer.Add(rules, bytes);
        bytes[0] = 2;
        Assert.True(buffer.RequiresCheckpoint);
        var row = new InstanceRow("actor", "counter", "data", InstanceStatus.Running, "1", 1, null, Creation: 1);
        var entry = Assert.Single(buffer.Seal(row).Entries);
        Assert.Equal(1, entry.Ordinal);
        Assert.Equal(new byte[] { 1 }, Assert.IsType<byte[]>(entry.Data));
    }

    [Fact]
    public void A_turn_cannot_switch_declarations_or_pass_a_different_copy_rule_to_the_same_mapper()
    {
        var actor = new Contributor(_ => { });
        var alternate = new ContributionRules(actor.Type, actor.ContributionTypes, ContributionRule.For<ActorValueRecord>(value => value));
        var buffer = new TurnContributions.Builder();
        buffer.Add(alternate, Omission);
        Assert.Throws<InvalidOperationException>(() => buffer.Add(WorkflowRules, Omission));
        var entries = buffer.Seal(new InstanceRow("actor", actor.Type, "data", InstanceStatus.Running, "1", 1, null, Creation: 1));
        var mapper = new Mapper((value, _, rows) => rows.Stage(value.Key));
        var bindings = new ContributionBindings([actor], [ContributionMapper.For<ActorValueRecord, string>(actor.Type, WorkflowRules, mapper)]);
        Assert.False(bindings.Supports(entries));
        var staged = new List<object>();
        Assert.Throws<InvalidOperationException>(() => bindings.Stage(entries, "tenant", "id", 1, 10, staged.Add));
        Assert.Empty(staged);
    }

    [Fact]
    public void A_rule_cannot_substitute_another_runtime_type()
    {
        var rules = new ContributionRules("counter", [typeof(object)], ContributionRule.For<object>(_ => new CounterSample(1)));
        Assert.Throws<InvalidOperationException>(() => rules.Capture(new object()));
    }
}
