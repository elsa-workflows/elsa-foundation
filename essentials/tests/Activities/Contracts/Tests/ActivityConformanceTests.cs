using System.Text.Json;
using Elsa.Activities.Testing;
using Xunit;

namespace Elsa.Activities.Contracts.Tests;

public sealed class ActivityConformanceTests
{
    private static readonly ActivityExecutionContext Context = new("run", "node", "", 0, "effect");
    private static readonly CompositeInputs Children = new(
        new Dictionary<string, IReadOnlyList<string>> { ["body"] = ["child"] }, new Dictionary<string, JsonElement>());

    [Fact]
    public Task Leaf_replays_from_a_fresh_instance() =>
        ActivityConformance.Check(new ActivityScenario<SampleLeaf>(() => new(), async run =>
        {
            var transition = await run.ExecuteAsync(Context);
            Assert.Equal(ActivityTransitionKind.Complete, transition.Kind);
            Assert.Equal(42, transition.Result!.Value.GetInt32());
            var reply = Assert.IsType<Effect.Response>(Assert.Single(transition.Effects!));
            Assert.Equal(42, reply.Item!.Value.GetInt32());
        }));

    [Theory]
    [InlineData("single")]
    [InlineData("empty")]
    [InlineData("ordered")]
    public void Serialization_preserves_the_optional_ordered_outcomes(string shape)
    {
        string[]? outcomes = shape switch { "empty" => [], "ordered" => ["Audit", "Approved"], _ => null };
        var transition = new ActivityTransition(ActivityTransitionKind.Complete, Outcome: "Done") { Outcomes = outcomes };
        var json = JsonSerializer.SerializeToElement(transition);
        var restored = json.Deserialize<ActivityTransition>()!;

        Assert.Equal(outcomes is not null, json.TryGetProperty(nameof(ActivityTransition.Outcomes), out _));
        Assert.Equal(outcomes, restored.Outcomes);
        Assert.Equal("Done", restored.Outcome);
    }

    [Fact]
    public Task Waiting_activity_round_trips_and_migrates_state() =>
        ActivityConformance.Check(new ActivityScenario<SampleWait>(() => new(), async run =>
        {
            var start = await run.ExecuteAsync(Context, JsonSerializer.SerializeToElement("first"));
            Assert.Equal(new Wait.Event("sample:resume", "stamp"), Assert.Single(start.Waits!));

            var next = await run.ResumeAsync(Context, JsonSerializer.SerializeToElement("second"));
            Assert.Equal("first:second", next.Result!.Value.GetString());

            run.MigrateState(1, JsonSerializer.SerializeToElement("previous"));
            var migrated = await run.ResumeAsync(Context, JsonSerializer.SerializeToElement("next"));
            Assert.Equal("previous:next", migrated.Result!.Value.GetString());
        }));

    [Fact]
    public Task Composite_replays_children_with_distinct_iteration_paths() =>
        ActivityConformance.Check(new ActivityScenario<SampleComposite>(() => new(), run =>
        {
            Assert.Empty(run.StartChildren(null));
            var structure = JsonSerializer.SerializeToElement(new { });
            Assert.NotNull(run.MigrateStructure(new StructureMove(structure, structure, null)).Refusal);
            Assert.Null(run.StartComposite(Context, Children));
            Assert.Null(run.PrepareRetry(Assert.Single(run.Running)));
            Assert.Null(run.CompleteChild(Context, Children, Complete(Assert.Single(run.Running))));
            var completed = run.CompleteChild(Context, Children, Complete(Assert.Single(run.Running)));
            Assert.Equal("Done", completed?.Outcome);
            Assert.Empty(run.Running);
            return Task.CompletedTask;
        }));

    [Fact]
    public async Task Reused_activations_and_iteration_paths_are_refused()
    {
        var retained = new SampleLeaf();
        var reused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ActivityConformance.Check(new ActivityScenario<SampleLeaf>(() => retained, async run =>
                await run.ExecuteAsync(Context))));
        Assert.Contains("fresh activity", reused.Message);

        var repeated = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ActivityConformance.Check(new ActivityScenario<RepeatedComposite>(() => new(), run =>
            {
                run.StartComposite(Context, Children);
                run.CompleteChild(Context, Children, Complete(Assert.Single(run.Running)));
                return Task.CompletedTask;
            })));
        Assert.Contains("reused an iteration path", repeated.Message);
    }

    [Fact]
    public async Task Scheduling_the_same_child_with_a_different_retry_mode_fails_replay()
    {
        var creations = 0;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ActivityConformance.Check(new ActivityScenario<ChangingRetryModeComposite>(() => new(++creations == 2), run =>
            {
                run.StartComposite(Context, Children);
                return Task.CompletedTask;
            })));
        Assert.Equal("Composite commands changed during replay.", error.Message);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Conformance_distinguishes_direct_fault_from_child_fault_propagation(bool firstPropagates, bool replayPropagates)
    {
        var delivered = 0;
        var fault = new ActivityFault("sample.fault", "The first child failed.", category: "Sample", faultType: "Invalid");

        Task Check() => ActivityConformance.Check(new ActivityScenario<FaultingFork>(() => new((context, child) =>
        {
            if (++delivered == 1 ? firstPropagates : replayPropagates)
                context.PropagateChildFault(child);
            else
                context.Fault(child.Fault);
        }), run =>
        {
            run.StartComposite(Context, ForkChildren);
            Assert.Equal(2, run.Running.Count);
            var transition = run.FaultChild(Context, ForkChildren, Failed(run.Running[0], fault));
            Assert.Equal(ActivityTransitionKind.Fault, transition!.Kind);
            Assert.Equal(fault, transition.Fault);
            if (firstPropagates == replayPropagates)
            {
                string[] expectedChildren = firstPropagates ? ["sibling"] : [];
                Assert.Equal(expectedChildren, run.Running.Select(child => child.Child));
            }
            return Task.CompletedTask;
        }));

        if (firstPropagates == replayPropagates)
            await Check();
        else
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(Check);
            Assert.Equal("Composite commands changed during replay.", error.Message);
        }

        Assert.Equal(2, delivered);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Conformance_refuses_a_copy_or_an_earlier_replays_child_fault(bool copy)
    {
        ChildFaulted? earlier = null;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ActivityConformance.Check(new ActivityScenario<FaultingFork>(() => new((context, child) =>
            {
                earlier ??= child;
                context.PropagateChildFault(copy ? child with { } : earlier);
            }), run =>
            {
                run.StartComposite(Context, ForkChildren);
                run.FaultChild(Context, ForkChildren, Failed(run.Running[0], new ActivityFault("sample.fault", "The first child failed.")));
                return Task.CompletedTask;
            })));

        Assert.Equal("The composite can propagate only the fault delivered to its current callback.", error.Message);
    }

    [Fact]
    public async Task Conformance_refuses_a_child_fault_from_a_previous_callback()
    {
        ChildFaulted? earlier = null;
        var fault = new ActivityFault("sample.fault", "A child failed.");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ActivityConformance.Check(new ActivityScenario<FaultingFork>(() => new((context, child) =>
            {
                if (child.Child == "first")
                    earlier = child;
                else
                    context.PropagateChildFault(earlier!);
            }), run =>
            {
                run.StartComposite(Context, ForkChildren);
                Assert.Null(run.FaultChild(Context, ForkChildren, Failed(run.Running[0], fault)));
                run.FaultChild(Context, ForkChildren, Failed(Assert.Single(run.Running), fault));
                return Task.CompletedTask;
            })));

        Assert.Equal("The composite can propagate only the fault delivered to its current callback.", error.Message);
    }

    private static readonly CompositeInputs ForkChildren = new(
        new Dictionary<string, IReadOnlyList<string>> { ["branches"] = ["first", "sibling"] },
        new Dictionary<string, JsonElement>());

    private static ChildFaulted Failed(ChildActivation child, ActivityFault fault) => new(child.Activation, child.Child, fault, child.Tag);

    private sealed class FaultingFork(Action<CompositeContext, ChildFaulted> faultChild) : CompositeActivity
    {
        public override void Execute(CompositeContext context)
        {
            foreach (var child in context.Children("branches"))
                context.Schedule(child);
        }

        public override void OnChildCompleted(CompositeContext context, ChildCompleted child) => context.Complete();
        public override void OnChildFaulted(CompositeContext context, ChildFaulted child) => faultChild(context, child);
    }

    [Fact]
    public async Task Conformance_compares_the_contents_of_waits()
    {
        var count = 0;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ActivityConformance.Check(new ActivityScenario<ChangingWait>(() => new(++count), async run =>
                await run.ExecuteAsync(Context))));
        Assert.Contains("transition changed during replay", error.Message);
    }

    [Fact]
    public async Task Replay_snapshots_mutable_waits_before_the_next_callback()
    {
        var waits = new List<Wait>();
        var count = 0;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ActivityConformance.Check(new ActivityScenario<SharedWaits>(() => new(waits, ++count), async run =>
                await run.ExecuteAsync(Context))));
        Assert.Contains("transition changed during replay", error.Message);
    }

    [Theory]
    [InlineData("Audit", "Rejected")]
    [InlineData("Approved", "Audit")]
    public async Task Replay_snapshots_mutable_outcomes_before_the_next_execution(string replayFirst, string replaySecond)
    {
        var shared = new List<string>();
        var callbacks = 0;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ActivityConformance.Check(new ActivityScenario<TransitionLeaf>(() => new(() =>
                SelectOutcomes(shared, ++callbacks == 1 ? ["Audit", "Approved"] : [replayFirst, replaySecond])),
                async run => await run.ExecuteAsync(Context))));

        Assert.Equal("Activity transition changed during replay.", error.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Audit|Approved")]
    public Task Stable_replayed_outcomes_keep_their_presence_and_order(string? selection)
    {
        var expected = selection?.Split('|', StringSplitOptions.RemoveEmptyEntries);
        var shared = new List<string>();
        return ActivityConformance.Check(new ActivityScenario<TransitionLeaf>(() => new(() => SelectOutcomes(shared, expected)), async run =>
        {
            var transition = await run.ExecuteAsync(Context);
            shared.Clear();
            shared.Add("LaterSelection");

            Assert.Equal(expected, transition.Outcomes);
            Assert.Equal("Done", transition.Outcome);
        }));
    }

    [Fact]
    public async Task Replay_snapshots_mutable_outcomes_before_the_next_cancellation()
    {
        var shared = new List<string>();
        var callbacks = 0;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ActivityConformance.Check(new ActivityScenario<TransitionWait>(() => new(cancel: () =>
                SelectOutcomes(shared, ++callbacks == 1 ? ["First"] : ["Second"])), async run =>
            {
                await run.ExecuteAsync(Context);
                await run.CancelAsync(Context);
            })));

        Assert.Equal("Cancellation changed during replay.", error.Message);
    }

    [Fact]
    public async Task A_suspension_requires_state_and_a_wait()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ActivityConformance.Check(new ActivityScenario<InvalidSuspension>(() => new(), async run =>
                await run.ExecuteAsync(Context))));
        Assert.Contains("state and at least one wait", error.Message);
    }

    [Fact]
    public async Task Migrated_state_must_reach_a_real_callback()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ActivityConformance.Check(new ActivityScenario<SampleWait>(() => new(), async run =>
            {
                await run.ExecuteAsync(Context);
                run.MigrateState(1, JsonSerializer.SerializeToElement("previous"));
            })));
        Assert.Contains("Exercise state migrated from version 1", error.Message);
    }

    [Fact]
    public async Task Fresh_execution_invalidates_pending_migration_proof()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ActivityConformance.Check(new ActivityScenario<SampleWait>(() => new(), async run =>
            {
                run.MigrateState(1, JsonSerializer.SerializeToElement("previous"));
                await run.ExecuteAsync(Context, JsonSerializer.SerializeToElement("new"));
                await run.ResumeAsync(Context, JsonSerializer.SerializeToElement("event"));
            })));
        Assert.Contains("Exercise state migrated from version 1", error.Message);
    }

    [Fact]
    public Task Explicit_json_null_survives_suspension_and_resume() =>
        ActivityConformance.Check(new ActivityScenario<NullableWait>(() => new(), async run =>
        {
            var suspended = await run.ExecuteAsync(Context);
            Assert.Equal(JsonValueKind.Null, suspended.State!.Value.ValueKind);
            Assert.Equal("empty", (await run.ResumeAsync(Context)).Result!.Value.GetString());
        }));

    [Fact]
    public Task Pure_probes_use_an_unbound_instance() =>
        ActivityConformance.Check(new ActivityScenario<InputProbe>(() => new(), run =>
        {
            Assert.Equal("unbound", Assert.Single(run.StartChildren(null)));
            run.StartComposite(Context, Children);
            Assert.Single(run.Running);
            return Task.CompletedTask;
        }, (activity, _) => activity.Limit = 42));

    [Fact]
    public async Task Composite_state_reads_use_strict_number_handling()
    {
        await Assert.ThrowsAsync<JsonException>(() =>
            ActivityConformance.Check(new ActivityScenario<QuotedStateComposite>(() => new(), run =>
            {
                run.StartComposite(Context, Children);
                run.CompleteChild(Context, Children, Complete(Assert.Single(run.Running)));
                return Task.CompletedTask;
            })));
    }

    [Fact]
    public async Task A_caught_decode_failure_does_not_prove_a_migration()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ActivityConformance.Check(new ActivityScenario<UnreadableMigration>(() => new(), run =>
            {
                run.MigrateState(1, JsonSerializer.SerializeToElement("incompatible"));
                run.StartComposite(Context, Children);
                return Task.CompletedTask;
            })));
        Assert.Contains("Exercise state migrated from version 1", error.Message);
    }

    [Fact]
    public async Task Replay_captures_effect_payloads_before_the_next_activation()
    {
        JsonDocument? document = null;
        try
        {
            await ActivityConformance.Check(new ActivityScenario<BorrowedReply>(() => new(() =>
            {
                document?.Dispose();
                document = JsonDocument.Parse("42");
                return document.RootElement;
            }), async run =>
            {
                var transition = await run.ExecuteAsync(Context);
                var reply = Assert.IsType<Effect.Response>(Assert.Single(transition.Effects!));
                Assert.Equal(42, reply.Item!.Value.GetInt32());
            }));
        }
        finally
        {
            document?.Dispose();
        }
    }

    [Theory]
    [InlineData("execute", """["Yes"]""", """["Yes"]""")]
    [InlineData("execute", """["Yes"]""", """["No"]""")]
    [InlineData("resume", """["Yes"]""", """["Yes"]""")]
    [InlineData("resume", """["Yes"]""", """["No"]""")]
    [InlineData("cancellation", """["Yes"]""", """["Yes"]""")]
    [InlineData("cancellation", """["Yes"]""", """["No"]""")]
    [InlineData("execute", null, null)]
    [InlineData("execute", "null", "null")]
    [InlineData("execute", null, "null")]
    public async Task Replay_captures_computed_body_exit_selections(string callback, string? first, string? second)
    {
        JsonDocument? document = null;
        var callbacks = 0;
        try
        {
            if (first == second)
                await RunAsync();
            else
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(RunAsync);
                var phase = callback == "cancellation" ? "Cancellation" : "Activity transition";
                Assert.Equal($"{phase} changed during replay.", error.Message);
            }

            Assert.Equal(2, callbacks);
        }
        finally
        {
            document?.Dispose();
        }

        Task RunAsync() => callback == "execute"
            ? ActivityConformance.Check(new ActivityScenario<TransitionLeaf>(() => new(Next),
                async run => Verify(await run.ExecuteAsync(Context))))
            : ActivityConformance.Check(new ActivityScenario<TransitionWait>(() => new(resume: Next, cancel: Next), async run =>
            {
                await run.ExecuteAsync(Context);
                var transition = callback == "resume" ? await run.ResumeAsync(Context) : await run.CancelAsync(Context);
                Verify(transition);
            }));

        ActivityTransition Next()
        {
            document?.Dispose();
            var selection = ++callbacks == 1 ? first : second;
            document = selection is null ? null : JsonDocument.Parse(selection);
            return new ActivityTransition(ActivityTransitionKind.Complete)
                .With(new Effect.BodyExit("Done") { ComputedSelection = document?.RootElement });
        }

        void Verify(ActivityTransition? transition)
        {
            document?.Dispose();
            var exit = Assert.IsType<Effect.BodyExit>(Assert.Single(transition!.Effects!));
            Assert.Equal("Done", exit.Outcome);
            Assert.Equal(first, exit.ComputedSelection?.GetRawText());
        }
    }

    [Fact]
    public async Task Replay_captures_composite_results_before_the_next_activation()
    {
        JsonDocument? document = null;
        try
        {
            await ActivityConformance.Check(new ActivityScenario<BorrowedCompositeResult>(() => new(() =>
            {
                document?.Dispose();
                document = JsonDocument.Parse("42");
                return document.RootElement;
            }), run =>
            {
                var transition = run.StartComposite(Context, Children);
                Assert.Equal(42, transition!.Result!.Value.GetInt32());
                return Task.CompletedTask;
            }));
        }
        finally
        {
            document?.Dispose();
        }
    }

    [Fact]
    public async Task A_running_child_retains_its_original_iteration_path()
    {
        var inputs = new CompositeInputs(
            new Dictionary<string, IReadOnlyList<string>> { ["body"] = ["first", "second"] },
            new Dictionary<string, JsonElement>());
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ActivityConformance.Check(new ActivityScenario<ChangingPathComposite>(() => new(), run =>
            {
                run.StartComposite(Context, inputs);
                run.CompleteChild(Context, inputs, Complete(run.Running[0]));
                return Task.CompletedTask;
            })));
        Assert.Contains("changed its iteration path while running", error.Message);
    }

    [Fact]
    public Task Each_scheduled_child_keeps_its_own_variables() =>
        ActivityConformance.Check(new ActivityScenario<SharedVariablesComposite>(() => new(), run =>
        {
            run.StartComposite(Context, Children);
            Assert.Equal(new[] { 1, 2 }, run.Running.Select(child => child.Variables["index"].GetInt32()));
            return Task.CompletedTask;
        }));

    [Fact]
    public void Contract_assembly_has_no_engine_or_host_dependencies()
    {
        var dependencies = typeof(IActivity).Assembly.GetReferencedAssemblies();
        Assert.All(dependencies, dependency =>
            Assert.True(dependency.Name is "Elsa.Primitives" or "netstandard" or "Microsoft.Extensions.DependencyInjection.Abstractions" ||
                        dependency.Name?.StartsWith("System.", StringComparison.Ordinal) == true,
                $"The activity contract depends on {dependency.Name}."));
    }

    private static ChildCompleted Complete(ChildActivation child) => new(child.Activation, child.Child, "Done", null, child.Tag);

    private sealed class ChangingRetryModeComposite(bool retry) : CompositeActivity
    {
        public override void Execute(CompositeContext context)
        {
            var child = Assert.Single(context.Children("body"));
            if (retry) context.ScheduleForRetry(child);
            else context.Schedule(child);
        }

        public override void OnChildCompleted(CompositeContext context, ChildCompleted child) => context.Complete();
    }

    [Activity("Acme.SampleLeaf")]
    private sealed class SampleLeaf : Activity<int>
    {
        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete(42).With(Effect.Reply(JsonSerializer.SerializeToElement(42))));
    }

    [Activity("Acme.SampleWait")]
    private sealed class SampleWait : StatefulActivity<string, ResumeState, string>
    {
        public override int StateVersion => 2;

        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context, string? start) =>
            ValueTask.FromResult(Suspend(new ResumeState(start ?? ""), Wait.On("sample:resume", "stamp")));

        protected override ValueTask<ActivityTransition> ResumeAsync(ActivityExecutionContext context, ResumeState state, string? payload) =>
            ValueTask.FromResult(Complete($"{state.Prefix}:{payload}"));

        public override JsonElement MigrateState(int fromVersion, JsonElement state) =>
            fromVersion == 1
                ? JsonSerializer.SerializeToElement(new ResumeState(state.GetString()!))
                : base.MigrateState(fromVersion, state);
    }

    private sealed record ResumeState(string Prefix);

    [Activity("Acme.ChangingWait")]
    private sealed class ChangingWait(int number) : StatefulActivity<int, int, int>
    {
        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context, int start) =>
            ValueTask.FromResult(Suspend(0, Wait.On($"sample:{number}")));

        protected override ValueTask<ActivityTransition> ResumeAsync(ActivityExecutionContext context, int state, int payload) =>
            ValueTask.FromResult(Complete(state));
    }

    [Activity("Acme.SampleComposite")]
    private class SampleComposite : CompositeActivity
    {
        public override void Execute(CompositeContext context)
        {
            context.SetState(1);
            context.Schedule(context.Children("body")[0], "first");
        }

        public override void OnChildCompleted(CompositeContext context, ChildCompleted child)
        {
            if (context.GetState<int>() == 1)
            {
                context.SetState(2);
                context.Schedule(child.Child, "second");
                return;
            }

            context.Complete();
        }

        public override string? IterationOf(JsonElement? state, ChildActivation child) => state?.GetRawText();
    }

    private sealed class RepeatedComposite : SampleComposite
    {
        public override string IterationOf(JsonElement? state, ChildActivation child) => "once";
    }

    private sealed class SharedWaits(List<Wait> waits, int number) : IStatefulActivity
    {
        public int StateVersion => 1;

        public ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context, JsonElement? start)
        {
            waits.Clear();
            waits.Add(Wait.On($"sample:{number}"));
            return ValueTask.FromResult(new ActivityTransition(ActivityTransitionKind.Suspend,
                State: JsonSerializer.SerializeToElement(0), Waits: waits));
        }

        public ValueTask<ActivityTransition> ResumeAsync(ActivityExecutionContext context, JsonElement state, JsonElement? payload) =>
            ValueTask.FromResult(new ActivityTransition(ActivityTransitionKind.Complete));

        public ValueTask<ActivityTransition?> OnCancelled(ActivityExecutionContext context, JsonElement state) =>
            ValueTask.FromResult<ActivityTransition?>(null);

        public JsonElement MigrateState(int fromVersion, JsonElement state) => state;
    }

    private static ActivityTransition SelectOutcomes(List<string> shared, IReadOnlyList<string>? selected)
    {
        shared.Clear();
        if (selected is not null)
            shared.AddRange(selected);
        return new ActivityTransition(ActivityTransitionKind.Complete, Outcome: "Done")
        {
            Outcomes = selected is null ? null : shared
        };
    }

    private sealed class TransitionLeaf(Func<ActivityTransition> select) : IActivity
    {
        public ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) => ValueTask.FromResult(select());
    }

    private sealed class TransitionWait(Func<ActivityTransition>? resume = null, Func<ActivityTransition>? cancel = null) : StatefulActivity<int, int, int>
    {
        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context, int start) =>
            ValueTask.FromResult(Suspend(0, Wait.On("sample:cancel")));

        protected override ValueTask<ActivityTransition> ResumeAsync(ActivityExecutionContext context, int state, int payload) =>
            ValueTask.FromResult(resume?.Invoke() ?? Complete(state));

        protected override ValueTask<ActivityTransition?> OnCancelled(ActivityExecutionContext context, int state) =>
            ValueTask.FromResult(cancel?.Invoke());
    }

    private sealed class InvalidSuspension : IActivity
    {
        public ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(new ActivityTransition(ActivityTransitionKind.Suspend));
    }

    private sealed class NullableWait : StatefulActivity<string, string?, string>
    {
        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context, string? start) =>
            ValueTask.FromResult(Suspend(null, Wait.On("sample:resume")));

        protected override ValueTask<ActivityTransition> ResumeAsync(ActivityExecutionContext context, string? state, string? payload) =>
            ValueTask.FromResult(Complete(state ?? "empty"));
    }

    private sealed class InputProbe : SampleComposite
    {
        [ActivityInput]
        public int Limit { get; set; }

        public override void Execute(CompositeContext context)
        {
            Assert.Equal(42, Limit);
            base.Execute(context);
        }

        public override IReadOnlyList<string> StartChildren(JsonElement? structure) => [Limit == 0 ? "unbound" : "bound"];

        public override string? IterationOf(JsonElement? state, ChildActivation child)
        {
            Assert.Equal(0, Limit);
            return base.IterationOf(state, child);
        }
    }

    private sealed class QuotedStateComposite : SampleComposite
    {
        public override void Execute(CompositeContext context)
        {
            context.SetState("1");
            context.Schedule(context.Children("body")[0]);
        }
    }

    private sealed class UnreadableMigration : SampleComposite
    {
        public override int StateVersion => 2;

        public override JsonElement MigrateState(int fromVersion, JsonElement state) => state;

        public override void Execute(CompositeContext context)
        {
            try
            {
                context.GetState<int>();
            }
            catch (JsonException)
            {
                // A fallback path must not count as a successful read of the migrated state.
            }
            base.Execute(context);
        }
    }

    private sealed class BorrowedReply(Func<JsonElement> read) : IActivity
    {
        public ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(new ActivityTransition(ActivityTransitionKind.Complete).With(Effect.Reply(read())));
    }

    private sealed class BorrowedCompositeResult(Func<JsonElement> read) : SampleComposite
    {
        public override void Execute(CompositeContext context) => context.Complete(result: read());
    }

    private sealed class ChangingPathComposite : SampleComposite
    {
        public override void Execute(CompositeContext context)
        {
            context.SetState(1);
            foreach (var child in context.Children("body"))
                context.Schedule(child);
        }

        public override void OnChildCompleted(CompositeContext context, ChildCompleted child) => context.SetState(2);
    }

    private sealed class SharedVariablesComposite : SampleComposite
    {
        public override void Execute(CompositeContext context)
        {
            var variables = new Dictionary<string, JsonElement>();
            for (var index = 1; index <= 2; index++)
            {
                variables["index"] = JsonSerializer.SerializeToElement(index);
                context.Schedule(context.Children("body")[0], variables: variables);
            }
        }

        public override string IterationOf(JsonElement? state, ChildActivation child) => child.Variables["index"].GetRawText();
    }
}
