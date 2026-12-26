extern alias ActivityKit;

using System.Text.Json;
using Xunit;
using Contract = global::Elsa.Activities;
using Kit = ActivityKit::Elsa.Activities.Testing;
using SequenceActivity = Elsa.Activities.Sequence.Activities.Sequence;

namespace Elsa.Activities.Sequence.Tests;

public sealed class CompositeConformanceTests
{
    [Fact]
    public Task Sequence_replays_children_and_migrates_only_after_the_running_prefix() =>
        Kit.ActivityConformance.Check(new Kit.ActivityScenario<SequenceActivity>(() => new(), run =>
        {
            var context = new Contract.ActivityExecutionContext("run", "sequence", "", 0, "effect");
            var structure = Structure("first", "waiting", "after");
            var inputs = new Kit.CompositeInputs(new Dictionary<string, IReadOnlyList<string>>
                { [SequenceActivity.ActivitiesSlotName] = ["waiting", "after", "first"] }, new Dictionary<string, JsonElement>(), structure);
            Assert.Equal(["first"], run.StartChildren(structure));
            Assert.Null(run.StartComposite(context, inputs));
            var first = Assert.Single(run.Running);
            Assert.NotNull(run.PrepareRetry(first));
            Assert.Null(run.CompleteChild(context, inputs, Completed(first)));
            var waiting = Assert.Single(run.Running);
            Assert.Equal("waiting", waiting.Child);
            Assert.Null(run.PrepareRetry(first));
            Assert.Null(run.MigrateStructure(new(structure, Structure("first", "waiting", "different"), run.State)).Refusal);
            Assert.NotNull(run.MigrateStructure(new(structure, Structure("waiting", "first", "after"), run.State)).Refusal);
            Assert.Null(run.CompleteChild(context, inputs, Completed(waiting)));
            Assert.Equal("Done", run.CompleteChild(context, inputs, Completed(Assert.Single(run.Running)))?.Outcome);
            Assert.Empty(run.Running);
            return Task.CompletedTask;
        }));

    [Fact]
    public Task Sequence_propagates_break_without_scheduling_its_successor() =>
        Kit.ActivityConformance.Check(new Kit.ActivityScenario<SequenceActivity>(() => new(), run =>
        {
            var context = new Contract.ActivityExecutionContext("run", "sequence", "", 0, "effect");
            var inputs = new Kit.CompositeInputs(new Dictionary<string, IReadOnlyList<string>>
                { [SequenceActivity.ActivitiesSlotName] = ["branch", "never"] }, new Dictionary<string, JsonElement>(),
                Structure("branch", "never"));
            Assert.Null(run.StartComposite(context, inputs));
            var branch = Assert.Single(run.Running);
            Assert.Equal("branch", branch.Child);

            var completed = run.CompleteChild(context, inputs, Completed(branch) with { Outcomes = ["Done", "Break"] });
            Assert.Equal("Break", completed?.Outcome);
            Assert.Empty(run.Running);
            return Task.CompletedTask;
        }));

    private static JsonElement Structure(params string[] activities) => JsonSerializer.SerializeToElement(new { activities });

    private static Contract.ChildCompleted Completed(Contract.ChildActivation child) =>
        new(child.Activation, child.Child, "Done", null, child.Tag);
}
