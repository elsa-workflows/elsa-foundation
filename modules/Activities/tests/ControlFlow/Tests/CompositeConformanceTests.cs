extern alias ActivityKit;

using System.Text.Json;
using Xunit;
using Contract = global::Elsa.Activities;
using Kit = ActivityKit::Elsa.Activities.Testing;
using ForActivity = Elsa.Activities.For.Activities.For;
using ForEachActivity = Elsa.Activities.ForEach.Activities.ForEach;
using IfActivity = Elsa.Activities.If.Activities.If;
using SwitchActivity = Elsa.Activities.Switch.Activities.Switch;
using WhileActivity = Elsa.Activities.While.Activities.While;
using DoActivity = Elsa.Activities.Do.Activities.Do;
using ParallelForEachActivity = Elsa.Activities.ParallelForEach.Activities.ParallelForEach;
using ParallelActivity = Elsa.Activities.Parallel.Activities.Parallel;

namespace Elsa.Activities.ControlFlow.Tests;

public sealed class CompositeConformanceTests
{
    private static readonly Contract.ActivityExecutionContext Context = new("run", "node", "", 0, "effect");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData(true, "yes", "no", "True", "False")]
    [InlineData(false, "no", "yes", "False", "True")]
    public Task If_replays_the_chosen_branch_and_can_change_the_untaken_branch(
        bool condition, string selected, string untaken, string outcome, string otherOutcome) =>
        Kit.ActivityConformance.Check(new Kit.ActivityScenario<IfActivity>(() => new(), run =>
        {
            var structure = Encode(new { then = "yes", @else = "no" });
            var inputs = new Kit.CompositeInputs(new Dictionary<string, IReadOnlyList<string>>
            {
                [IfActivity.ThenSlotName] = ["yes"], [IfActivity.ElseSlotName] = ["no"]
            }, new Dictionary<string, JsonElement> { ["Condition"] = Encode(condition) }, structure);
            Assert.Empty(run.StartChildren(structure));
            Assert.Null(run.StartComposite(Context, inputs));
            var chosen = Assert.Single(run.Running);
            Assert.Equal((selected, outcome), (chosen.Child, chosen.Tag));
            Assert.Equal(run.State?.GetRawText(), run.PrepareRetry(chosen)?.GetRawText());
            Assert.Null(run.PrepareRetry(chosen with { Child = untaken }));
            Assert.Null(run.PrepareRetry(chosen with { Tag = otherOutcome }));
            Assert.Null(run.PrepareRetry(chosen with { Tag = null }));
            var changeElse = Encode(new { then = "yes", @else = "different" });
            var changeThen = Encode(new { then = "different", @else = "no" });
            Assert.Null(run.MigrateStructure(new(structure, condition ? changeElse : changeThen, run.State)).Refusal);
            Assert.NotNull(run.MigrateStructure(new(structure, condition ? changeThen : changeElse, run.State)).Refusal);
            var changedInput = inputs with { Inputs = new Dictionary<string, JsonElement> { ["Condition"] = Encode(!condition) } };
            Assert.Equal(outcome, run.CompleteChild(Context, changedInput, Completed(chosen))?.Outcome);
            return Task.CompletedTask;
        }));

    [Theory]
    [InlineData(false, "False")]
    [InlineData(true, "Break")]
    public Task If_uses_false_for_an_omitted_condition_and_propagates_break(bool hasElse, string expected) =>
        Kit.ActivityConformance.Check(new Kit.ActivityScenario<IfActivity>(() => new(), run =>
        {
            var inputs = new Kit.CompositeInputs(new Dictionary<string, IReadOnlyList<string>>
            {
                [IfActivity.ThenSlotName] = ["yes"],
                [IfActivity.ElseSlotName] = hasElse ? ["no"] : []
            }, new Dictionary<string, JsonElement>(), Encode(new { then = "yes", @else = hasElse ? "no" : null }));
            var transition = run.StartComposite(Context, inputs);
            if (hasElse)
            {
                Assert.Null(transition);
                var chosen = Assert.Single(run.Running);
                Assert.Equal("no", chosen.Child);
                transition = run.CompleteChild(Context, inputs, Completed(chosen) with { Outcomes = ["Done", "Break"] });
            }

            Assert.Equal(expected, transition?.Outcome);
            Assert.Empty(run.Running);
            return Task.CompletedTask;
        }));

    [Fact]
    public Task Switch_replays_the_ordered_selection_with_an_empty_case() =>
        Kit.ActivityConformance.Check(new Kit.ActivityScenario<SwitchActivity>(() => new(), run =>
        {
            var structure = Encode(new
            {
                mode = "MatchAny",
                cases = new[]
                {
                    new { match = "Notify", conditionInputKey = "a", activity = (string?)"notify" },
                    new { match = "Empty", conditionInputKey = "b", activity = (string?)null },
                    new { match = "Approved", conditionInputKey = "c", activity = (string?)"approve" }
                }
            });
            var inputs = new Kit.CompositeInputs(new Dictionary<string, IReadOnlyList<string>>
            {
                [SwitchActivity.CaseSlotName("Notify")] = ["notify"], [SwitchActivity.CaseSlotName("Approved")] = ["approve"]
            }, new Dictionary<string, JsonElement> { ["a"] = Encode(true), ["b"] = Encode(true), ["c"] = Encode(true) }, structure);
            Assert.Empty(run.StartChildren(structure));
            Assert.Null(run.StartComposite(Context, inputs));
            var completed = run.Running[1];
            Assert.Null(run.CompleteChild(Context, inputs, Completed(completed)));
            var pending = Assert.Single(run.Running);
            Assert.Null(pending.Tag);
            Assert.Equal(run.State?.GetRawText(), run.PrepareRetry(pending)?.GetRawText());
            Assert.Null(run.PrepareRetry(completed));
            Assert.Null(run.PrepareRetry(pending with { Child = "unrelated" }));
            Assert.Null(run.PrepareRetry(pending with { Tag = "Notify" }));
            Assert.Null(run.PrepareRetry(pending with { Tag = "" }));
            var changedInput = inputs with { Inputs = new Dictionary<string, JsonElement>() };
            Assert.Equal(["Notify", "Empty", "Approved"], run.CompleteChild(Context, changedInput, Completed(pending))?.Outcomes);
            Assert.Empty(run.Running);
            return Task.CompletedTask;
        }));

    [Fact]
    public Task For_replays_distinct_indices_from_its_pinned_range() =>
        Kit.ActivityConformance.Check(new Kit.ActivityScenario<ForActivity>(() => new(), run =>
        {
            var inputs = Body(ForActivity.BodySlotName, new Dictionary<string, JsonElement> { ["Step"] = Encode(2), ["End"] = Encode(4) });
            Assert.Null(run.StartComposite(Context, inputs));
            var first = Assert.Single(run.Running);
            Assert.Equal(0, first.Variables["index"].GetInt32());
            Assert.Equal(run.State?.GetRawText(), run.PrepareRetry(first)?.GetRawText());
            var changed = inputs with { Inputs = new Dictionary<string, JsonElement> { ["End"] = Encode(0) } };
            Assert.Null(run.CompleteChild(Context, changed, Completed(first)));
            var second = Assert.Single(run.Running);
            Assert.Equal(2, second.Variables["index"].GetInt32());
            Assert.Equal(run.State?.GetRawText(), run.PrepareRetry(second)?.GetRawText());
            Assert.Null(run.PrepareRetry(first));
            Assert.Null(run.PrepareRetry(second with { Child = "other" }));
            Assert.Null(run.PrepareRetry(second with { Tag = first.Tag }));
            Assert.Null(run.PrepareRetry(second with { Variables = first.Variables }));
            Assert.Null(run.PrepareRetry(second with { Variables = new Dictionary<string, JsonElement>() }));
            Assert.Equal("Done", run.CompleteChild(Context, changed, Completed(second))?.Outcome);
            return Task.CompletedTask;
        }));

    [Theory]
    [InlineData(5, 1, -2, true, new[] { 5, 3, 1 })]
    [InlineData(5, 1, -2, false, new[] { 5, 3 })]
    [InlineData(1, 5, -2, true, new int[0])]
    [InlineData(1, 1, 1, false, new int[0])]
    [InlineData(int.MaxValue - 1, int.MaxValue, 2, true, new[] { int.MaxValue - 1 })]
    public Task For_preserves_direction_bounds_and_continue(int start, int end, int step, bool inclusive, int[] expected) =>
        Kit.ActivityConformance.Check(new Kit.ActivityScenario<ForActivity>(() => new(), run =>
        {
            var inputs = Body(ForActivity.BodySlotName, new Dictionary<string, JsonElement>
            {
                ["Start"] = Encode(start), ["End"] = Encode(end), ["Step"] = Encode(step), ["EndInclusive"] = Encode(inclusive)
            });
            var transition = run.StartComposite(Context, inputs);
            foreach (var index in expected)
            {
                Assert.Null(transition);
                var pass = Assert.Single(run.Running);
                Assert.Equal(index, pass.Variables["index"].GetInt32());
                transition = run.CompleteChild(Context, inputs, Completed(pass) with { Outcome = "Continue" });
            }

            Assert.Equal("Done", transition?.Outcome);
            Assert.Empty(run.Running);
            return Task.CompletedTask;
        }));

    [Fact]
    public Task For_refuses_zero_step_without_scheduling_its_body() =>
        Kit.ActivityConformance.Check(new Kit.ActivityScenario<ForActivity>(() => new(), run =>
        {
            var inputs = Body(ForActivity.BodySlotName, new Dictionary<string, JsonElement> { ["Step"] = Encode(0) });
            var transition = run.StartComposite(Context, inputs);
            Assert.Equal("for.step.invalid", transition?.Fault?.Code);
            Assert.Empty(run.Running);
            return Task.CompletedTask;
        }));

    [Fact]
    public Task ForEach_replays_a_hidden_index_without_losing_its_retry_obligation() =>
        Kit.ActivityConformance.Check(new Kit.ActivityScenario<ForEachActivity>(() => new(), run =>
        {
            var inputs = Body(ForEachActivity.BodySlotName, new Dictionary<string, JsonElement>
                { ["Collection"] = Encode(new[] { "a", "b" }), ["ExposeIndex"] = Encode(false) });
            Assert.Null(run.StartComposite(Context, inputs));
            var first = Assert.Single(run.Running);
            Assert.Equal("a", first.Variables["currentItem"].GetString());
            Assert.False(first.Variables.ContainsKey("currentIndex"));
            Assert.NotNull(run.PrepareRetry(first));
            Assert.Null(run.PrepareRetry(first with { Tag = "99" }));
            Assert.Null(run.CompleteChild(Context, inputs, Completed(first)));
            var second = Assert.Single(run.Running);
            Assert.Equal("b", second.Variables["currentItem"].GetString());
            Assert.Equal("Done", run.CompleteChild(Context, inputs, Completed(second))?.Outcome);
            return Task.CompletedTask;
        }));

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(1_000)]
    [InlineData(1_001)]
    public Task ForEach_preserves_empty_input_item_bounds_and_break(int? size) =>
        Kit.ActivityConformance.Check(new Kit.ActivityScenario<ForEachActivity>(() => new(), run =>
        {
            var items = size.HasValue ? Enumerable.Range(0, size.Value).ToArray() : null;
            var inputs = Body(ForEachActivity.BodySlotName, new Dictionary<string, JsonElement> { ["Collection"] = Encode(items) });
            var transition = run.StartComposite(Context, inputs);
            if (size == 1_000)
            {
                Assert.Null(transition);
                var first = Assert.Single(run.Running);
                Assert.Equal(0, first.Variables["currentItem"].GetInt32());
                Assert.Equal(0, first.Variables["currentIndex"].GetInt32());
                Assert.NotNull(run.PrepareRetry(first));
                Assert.Null(run.PrepareRetry(first with { Variables = new Dictionary<string, JsonElement> { ["currentItem"] = Encode(0) } }));
                Assert.Null(run.CompleteChild(Context, inputs, Completed(first) with { Outcome = "Continue" }));
                var second = Assert.Single(run.Running);
                Assert.Equal(1, second.Variables["currentItem"].GetInt32());
                Assert.Equal(1, second.Variables["currentIndex"].GetInt32());
                Assert.Null(run.PrepareRetry(first));
                transition = run.CompleteChild(Context, inputs, Completed(second) with { Outcomes = ["Done", "Break"] });
            }

            if (size == 1_001) Assert.Equal("foreach.items.limit", transition?.Fault?.Code);
            else Assert.Equal("Done", transition?.Outcome);
            Assert.Empty(run.Running);
            return Task.CompletedTask;
        }));

    [Fact]
    public Task ParallelForEach_fills_its_window_in_item_order_and_counts_each_pass_once() =>
        Kit.ActivityConformance.Check(new Kit.ActivityScenario<ParallelForEachActivity>(() => new(), run =>
        {
            var inputs = Body(ParallelForEachActivity.BodySlotName, new Dictionary<string, JsonElement>
                { ["Collection"] = Encode(new[] { "a", "b", "c", "d" }), ["MaxDegreeOfParallelism"] = Encode(2) });
            Assert.Null(run.StartComposite(Context, inputs));
            Assert.Equal(["a", "b"], Items());
            var (a, b) = (run.Running[0], run.Running[1]);
            Assert.Equal(1, b.Variables["currentIndex"].GetInt32());

            // The second pass ends first, and its Break ends that pass only.
            Assert.Null(run.CompleteChild(Context, inputs, Completed(b) with { Outcomes = ["Done", "Break"] }));
            Assert.Equal(["a", "c"], Items());
            Assert.NotNull(run.PrepareRetry(a));
            Assert.Null(run.PrepareRetry(b));
            Assert.Null(run.PrepareRetry(a with { Variables = b.Variables }));

            Assert.Null(run.CompleteChild(Context, inputs, Completed(a)));
            Assert.Equal(["c", "d"], Items());
            Assert.Null(run.CompleteChild(Context, inputs, Completed(run.Running[0])));
            Assert.Equal("Done", run.CompleteChild(Context, inputs, Completed(Assert.Single(run.Running)))?.Outcome);
            return Task.CompletedTask;

            string?[] Items() => run.Running.Select(pass => pass.Variables["currentItem"].GetString()).ToArray();
        }));

    [Theory]
    [InlineData(null, 16, null)]
    [InlineData(0, 16, null)]
    [InlineData(1_001, 16, "parallelforeach.items.limit")]
    [InlineData(3, 0, "parallelforeach.degree.invalid")]
    [InlineData(3, 65, "parallelforeach.degree.invalid")]
    public Task ParallelForEach_completes_without_items_and_refuses_values_outside_its_limits(int? size, int degree, string? fault) =>
        Kit.ActivityConformance.Check(new Kit.ActivityScenario<ParallelForEachActivity>(() => new(), run =>
        {
            var items = size.HasValue ? Enumerable.Range(0, size.Value).ToArray() : null;
            var transition = run.StartComposite(Context, Body(ParallelForEachActivity.BodySlotName, new Dictionary<string, JsonElement>
                { ["Collection"] = Encode(items), ["MaxDegreeOfParallelism"] = Encode(degree) }));
            Assert.Equal(fault, transition?.Fault?.Code);
            if (fault is null) Assert.Equal("Done", transition?.Outcome);
            Assert.Empty(run.Running);
            return Task.CompletedTask;
        }));

    [Fact]
    public Task ParallelForEach_starts_sixteen_passes_when_no_degree_is_set() =>
        Kit.ActivityConformance.Check(new Kit.ActivityScenario<ParallelForEachActivity>(() => new(), run =>
        {
            Assert.Null(run.StartComposite(Context, Body(ParallelForEachActivity.BodySlotName, new Dictionary<string, JsonElement>
                { ["Collection"] = Encode(Enumerable.Range(0, 20)), ["ExposeIndex"] = Encode(false) })));
            Assert.Equal(16, run.Running.Count);
            Assert.All(run.Running, pass => Assert.False(pass.Variables.ContainsKey("currentIndex")));
            return Task.CompletedTask;
        }));

    [Fact]
    public Task For_stops_on_a_body_break_before_the_next_index() =>
        Kit.ActivityConformance.Check(new Kit.ActivityScenario<ForActivity>(() => new(), run =>
        {
            var inputs = Body(ForActivity.BodySlotName, new Dictionary<string, JsonElement> { ["End"] = Encode(2) });
            Assert.Null(run.StartComposite(Context, inputs));
            var transition = run.CompleteChild(Context, inputs, Completed(Assert.Single(run.Running)) with { Outcomes = ["Done", "Break"] });
            Assert.Equal("Done", transition?.Outcome);
            Assert.Empty(run.Running);
            return Task.CompletedTask;
        }));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task While_replays_passes_until_the_condition_changes_or_the_body_breaks(bool breaks) =>
        CheckCondition(() => new WhileActivity(), WhileActivity.BodySlotName, breaks, canMoveWithSameBody: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Do_replays_passes_until_the_condition_changes_or_the_body_breaks(bool breaks) =>
        CheckCondition(() => new DoActivity(), DoActivity.BodySlotName, breaks, canMoveWithSameBody: false);

    [Fact]
    public Task Parallel_replays_the_threshold_and_preserves_a_pending_branch_for_retry() =>
        Kit.ActivityConformance.Check(new Kit.ActivityScenario<ParallelActivity>(() => new(), run =>
        {
            var slots = new Dictionary<string, IReadOnlyList<string>> { [ParallelActivity.BranchSlotName("a")] = ["a"], [ParallelActivity.BranchSlotName("b")] = ["b"], [ParallelActivity.BranchSlotName("c")] = ["c"] };
            var branches = new[] { new { name = "a", activity = "a" }, new { name = "b", activity = "b" }, new { name = "c", activity = "c" } };
            var structure = Encode(new { branches, threshold = 2 });
            var inputs = new Kit.CompositeInputs(slots, new Dictionary<string, JsonElement>(), structure);
            Assert.Null(run.StartComposite(Context, inputs));
            var first = run.Running[0];
            Assert.NotNull(run.PrepareRetry(first));
            Assert.Null(run.CompleteChild(Context, inputs, Completed(first)));
            Assert.Null(run.PrepareRetry(first));

            var reordered = Encode(new { branches = branches.Reverse(), threshold = 2 });
            var moved = run.MigrateStructure(new(structure, reordered, run.State));
            Assert.Null(moved.Refusal);
            Assert.True(JsonElement.DeepEquals(run.State!.Value, moved.State!.Value));
            Assert.NotNull(run.MigrateStructure(new(structure, Encode(new { branches, threshold = 3 }), run.State)).Refusal);
            Assert.Equal("Done", run.CompleteChild(Context, inputs, Completed(run.Running[0]))?.Outcome);
            Assert.Empty(run.Running);
            return Task.CompletedTask;
        }));

    private static Task CheckCondition<T>(Func<T> factory, string slot, bool breaks, bool canMoveWithSameBody)
        where T : Contract.CompositeActivity =>
        Kit.ActivityConformance.Check(new Kit.ActivityScenario<T>(factory, run =>
        {
            var inputs = Body(slot, new Dictionary<string, JsonElement> { ["Condition"] = Encode(true) });
            Assert.Null(run.StartComposite(Context, inputs));
            var first = Assert.Single(run.Running);
            Assert.Equal("1", first.Tag);
            Assert.Equal(run.State?.GetRawText(), run.PrepareRetry(first)?.GetRawText());
            var move = run.MigrateStructure(new(Encode(new { body = "body" }), Encode(new { body = "body", iterationValues = Array.Empty<string>() }), run.State));
            Assert.Equal(canMoveWithSameBody, move.Refusal is null);
            Assert.NotNull(run.MigrateStructure(new(Encode(new { body = "body" }), Encode(new { body = "other" }), run.State)).Refusal);
            Assert.Null(run.CompleteChild(Context, inputs, Completed(first) with { Outcome = "Continue" }));
            var second = Assert.Single(run.Running);
            Assert.Equal("2", second.Tag);
            Assert.Equal(run.State?.GetRawText(), run.PrepareRetry(second)?.GetRawText());
            Assert.Null(run.PrepareRetry(first));
            Assert.Null(run.PrepareRetry(second with { Child = "other" }));
            Assert.Null(run.PrepareRetry(second with { Tag = first.Tag }));
            Assert.Null(run.PrepareRetry(second with { Variables = new Dictionary<string, JsonElement> { ["index"] = Encode(2) } }));
            var stop = inputs with { Inputs = new Dictionary<string, JsonElement> { ["Condition"] = Encode(false) } };
            var transition = breaks
                ? run.CompleteChild(Context, inputs, Completed(second) with { Outcomes = ["Done", "Break"] })
                : run.CompleteChild(Context, stop, Completed(second));
            Assert.Equal("Done", transition?.Outcome);
            Assert.Empty(run.Running);
            return Task.CompletedTask;
        }));

    private static Kit.CompositeInputs Body(string slot, IReadOnlyDictionary<string, JsonElement> inputs) =>
        new(new Dictionary<string, IReadOnlyList<string>> { [slot] = ["body"] }, inputs, Encode(new { body = "body" }));

    private static Contract.ChildCompleted Completed(Contract.ChildActivation child) =>
        new(child.Activation, child.Child, "Done", null, child.Tag);

    private static JsonElement Encode<T>(T value) => JsonSerializer.SerializeToElement(value, Json);
}
