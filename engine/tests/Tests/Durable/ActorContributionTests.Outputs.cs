using System.Text;
using System.Text.Json.Nodes;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.InMemory.Testing;
using Xunit;
using WorkflowContributions = Elsa.Workflows.Engine.Actors.WorkflowContributions;

namespace Elsa.Workflows.Engine.Tests.Durable;

public sealed partial class ActorContributionTests
{
    private static readonly WorkflowOutputProjection NamesOnly = new("""["key"]""", null);

    [Fact]
    public async Task Ordinary_json_completion_is_opaque_and_does_not_contribute()
    {
        var actor = new Actor("counter", turn => turn.End(ActorStatus.Finished, new JsonObject { ["count"] = 1 }));
        var outcome = await Invoke(new ActorAdapter(new Headers(), actor), actor.Type);
        Assert.Equal(InstanceStatus.Finished, outcome.Row?.Status);
        Assert.Null(outcome.Contributions);
    }

    [Fact]
    public async Task The_selected_declaration_is_fixed_before_the_first_turn()
    {
        Type[] types = [typeof(WorkflowOutputProjection)];
        var actor = new Contributor(turn =>
        {
            var sink = (IActorContributionSink)turn;
            Assert.Throws<InvalidOperationException>(() => sink.Add(Omission));
            Assert.Throws<InvalidOperationException>(() => sink.Add<object>(NamesOnly));
            sink.Add(NamesOnly);
            Assert.Throws<InvalidOperationException>(() => sink.Add(NamesOnly));
            turn.End(ActorStatus.Finished);
        }) { ContributionTypes = types };
        var adapter = new ActorAdapter(new Headers(), new Actor("plain", _ => { }), auxiliaryActor: actor,
            supported: WorkflowContributions.Supported);
        types[0] = typeof(ActorValueRecord);
        var outcome = await Invoke(adapter, actor.Type);
        var entry = Assert.Single(outcome.Contributions!.Entries);
        Assert.Null(Assert.IsType<WorkflowOutputProjection>(entry.Data).Value);
        var valuesOnly = new Contributor(turn =>
            Assert.Throws<InvalidOperationException>(() => ((IActorContributionSink)turn).Add(NamesOnly)));
        Assert.Null((await Invoke(new ActorAdapter(new Headers(), valuesOnly,
            supported: WorkflowContributions.Supported), valuesOnly.Type)).Contributions);
    }

    [Fact]
    public void A_replacement_owner_cannot_swap_value_and_output_declarations()
    {
        var store = new InMemoryStore(1, () => 1);
        _ = new ActorAdapter(store, new Contributor(_ => { }),
            supported: WorkflowContributions.Supported, mappings: InMemoryWorkflowContributions.Supported);
        var changed = new Contributor(_ => { }) { ContributionTypes = [typeof(WorkflowOutputProjection)] };
        Assert.Throws<NotSupportedException>(() => new ActorAdapter(store, changed,
            supported: WorkflowContributions.Supported, mappings: InMemoryWorkflowContributions.Supported));
    }

    [Theory]
    [InlineData("[]", null)]
    [InlineData("[null]", null)]
    [InlineData("""["x","x"]""", "{}")]
    [InlineData("null", "{}")]
    [InlineData("""["x"]""", "[]")]
    [InlineData("""["x"]""", "{")]
    [InlineData("""["x"]""", "{} {}")]
    public async Task Rejected_output_cannot_corrupt_reads_or_leave_an_empty_batch(string names, string? body)
    {
        var actor = new Contributor(turn =>
        {
            var sink = (IActorContributionSink)turn;
            var projection = new WorkflowOutputProjection(names, body is null ? null : Encoding.UTF8.GetBytes(body));
            Assert.Throws<InvalidOperationException>(() => sink.Add(projection));
            turn.End(ActorStatus.Finished);
        }) { ContributionTypes = [typeof(WorkflowOutputProjection)] };
        var outcome = await Invoke(new ActorAdapter(new Headers(), actor, supported: WorkflowContributions.Supported), actor.Type);
        Assert.Null(outcome.Contributions);
    }

    [Fact]
    public void Invalid_utf8_and_unpaired_surrogates_are_rejected_before_publication()
    {
        var buffer = new TurnContributions.Builder();
        var invalid = """{"key":"x"}"""u8.ToArray();
        invalid[8] = 0xff;
        foreach (var bytes in new[] { invalid, """{"key":"\uD800"}"""u8.ToArray(), """{"\uDC00":1}"""u8.ToArray() })
            Assert.Throws<InvalidOperationException>(() => buffer.Add(WorkflowRules, new WorkflowOutputProjection(NamesOnly.Names, bytes)));
        buffer.Add(WorkflowRules, new WorkflowOutputProjection(NamesOnly.Names, """{"key":"\uD83D\uDCA0"}"""u8.ToArray()));
    }

    [Fact]
    public void Even_direct_batches_require_a_single_successful_terminal_checkpoint()
    {
        var row = new InstanceRow("actor", "recording", "data", InstanceStatus.Finished, "1", 1, null, Creation: 1);
        var invalid = new TurnContributions.Builder();
        invalid.Add(WorkflowRules, NamesOnly);
        Assert.Throws<InvalidOperationException>(() => invalid.Seal(row with { Status = InstanceStatus.Running }));
        var buffer = new TurnContributions.Builder();
        buffer.Add(WorkflowRules, NamesOnly);
        Assert.False(buffer.RequiresCheckpoint);
        Assert.Throws<InvalidOperationException>(() => buffer.Add(WorkflowRules, NamesOnly));
        var contributions = buffer.Seal(row);
        var turn = new TurnCommit(row.Id, row, null, [], [], [], [], [], "end") { Contributions = contributions };
        Assert.True(contributions.Matches(turn));
        Assert.False(contributions.Matches(turn with { OpensPark = true }));
        Assert.False(contributions.Matches(turn with { Row = row with { Status = InstanceStatus.Faulted } }));
        Assert.False(contributions.Matches(turn with { Row = row with { Status = InstanceStatus.Cancelled } }));
    }
}
