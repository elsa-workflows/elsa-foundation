using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Switch.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Services.Values;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activities = Elsa.Activities;
using Contract = Kernel.Foundation.Contracts;
using DoActivity = Elsa.Activities.Do.Activities.Do;
using ForActivity = Elsa.Activities.For.Activities.For;
using ForEachActivity = Elsa.Activities.ForEach.Activities.ForEach;
using IfActivity = Elsa.Activities.If.Activities.If;
using Models = Kernel.Model.Contracts;
using Native = Kernel.Native;
using SwitchActivity = Elsa.Activities.Switch.Activities.Switch;
using WhileActivity = Elsa.Activities.While.Activities.While;
using WorkflowActor = Kernel.WorkflowActor.WorkflowActor;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class SelectiveItemRetryTests
{
    private const string WhileAfterBody = "WhileAfterBody";
    private const string SwitchFirst = "SwitchFirst";

    [Theory]
    [InlineData(Types.If, true, true, true)]
    [InlineData(Types.Switch, true, true, true)]
    [InlineData(Types.ForEach, true, true, true)]
    [InlineData(Types.Do, true, true, true)]
    [InlineData(Types.For, true, true, true)]
    [InlineData(Types.While, true, true, true)]
    [InlineData(WhileAfterBody, true, true, true)]
    [InlineData(SwitchFirst, true, true, true)]
    [InlineData(Types.If, true, true, false)]
    [InlineData(Types.Switch, true, true, false)]
    [InlineData(Types.If, false, true, true)]
    [InlineData(Types.Switch, false, true, true)]
    [InlineData(Types.ForEach, false, true, true)]
    [InlineData(Types.Do, false, true, true)]
    [InlineData(Types.If, true, false, true)]
    [InlineData(Types.Switch, true, false, true)]
    [InlineData(Types.ForEach, true, false, true)]
    [InlineData(Types.Do, true, false, true)]
    [InlineData(Types.If, true, false, false)]
    [InlineData(Types.Switch, true, false, false)]
    [InlineData(Types.If, true, true, true, true)]
    [InlineData(Types.For, true, true, true, true)]
    [InlineData(WhileAfterBody, true, true, true, true)]
    public async Task A_composite_binding_fault_retains_the_exact_item_and_never_replays_a_completed_body(
        string type, bool failInputs, bool selective, bool continueWithIncidents, bool failWithNull = false)
    {
        using var services = RegisteredParallelTests.Host.BuildServices(collection =>
            Activities.ActivityServiceCollectionExtensions.AddActivity<RetryableItems>(collection));
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        var composites = new[] { Decision("first"), Decision("second"), Decision("valid") };
        var items = selective
            ? Node("items", "Tests.RetryableItems", descriptorType: Activities.ActivityRegistry.CatalogConsumer, slots: [Slot("Items", composites)])
            : Sequence("items", composites);
        var executable = Executable(Sequence("root", items, Leaf("successor", background: false)));
        if (continueWithIncidents)
            executable = WithIncidentStrategy(executable, IncidentStrategyBuiltIns.ContinueWithIncidentsReference);
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry);
        var trace = new List<string>();
        var inputs = new CompositeBindingProbe(type, failInputs, failWithNull, trace);
        var called = new List<string>();
        Native.NativeExecutionModel Open() => new(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            Expressions = inputs,
            RepeatableRegisteredInputs = true,
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>(), (native, context) =>
            {
                trace.Add("callback:" + native.Node.Id);
                return context;
            }),
            RunRegisteredLeaf = (call, _) =>
            {
                trace.Add("body:" + call.Node);
                called.Add(call.Node);
                return ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Complete, call.Node, Outcome: "Done"));
            }
        });

        var waiting = await DrainAsync(await NativeTurn.StartAsync(Open(), workflow, mode: Native.Modes.Durable));
        var pending = waiting.Native.Frames.Values.Where(frame => frame.Intervention is not null).ToDictionary(frame => frame.Node);
        if (failInputs)
        {
            foreach (var item in new[] { "first", "second" }.Where(item => trace.Contains("binding:" + item)))
            {
                var completedBody = type is Types.Do or WhileAfterBody;
                Assert.Equal(completedBody, called.Contains(item + "-body"));
                if (completedBody) Assert.True(trace.IndexOf("body:" + item + "-body") < trace.LastIndexOf("binding:" + item));
            }
        }

        if (type == SwitchFirst)
        {
            Assert.Equal(Contract.ActorStatus.Finished, waiting.Status);
            Assert.Empty(pending);
            Assert.Equal(["first-prefix", "second-prefix", "valid-prefix", "successor"], called);
            Assert.DoesNotContain(trace, entry => entry is "binding:first" or "binding:second" or "binding:valid");
            return;
        }
        if (!failInputs || !selective)
        {
            if (failInputs && !continueWithIncidents)
            {
                Assert.Equal(Contract.ActorStatus.Faulted, waiting.Status);
                Assert.Equal("expression.failed", waiting.SubStatus);
                Assert.Empty(pending);
                Assert.Empty(called);
                return;
            }
            Assert.Equal(Contract.ActorStatus.Finished, waiting.Status);
            Assert.Empty(pending);
            Assert.Equal(1, called.Count(node => node == "valid-body"));
            Assert.Equal(1, called.Count(node => node == "successor"));
            return;
        }

        Assert.True(waiting.Status == Contract.ActorStatus.Running && pending.Keys.Order().SequenceEqual(["first", "second"]),
            $"Expected both exact item selections. status={waiting.Status}; reason={waiting.SubStatus ?? "-"}; " +
            $"pending=[{string.Join(", ", pending.Keys)}]; trace=[{string.Join(", ", trace)}]");
        Assert.DoesNotContain("successor", called);
        Assert.Equal(1, called.Count(node => node == "valid-body"));
        VerifyCheckpointVersion(waiting.Native, Open(), 16, "Legacy native state contains unsupported composite input evaluation data.");
        var originalSecond = pending["second"];
        var malformed = JsonSerializer.Deserialize<Native.NativeState>(JsonSerializer.Serialize(waiting.Native))!;
        var malformedSource = malformed.Frames[originalSecond.Id];
        var malformedEvaluation = malformedSource.InputEvaluation!;
        var malformedPass = malformedEvaluation.Composite!;
        var callsBeforeMalformed = called.ToArray();
        malformedSource.InputEvaluation = malformedEvaluation with { Composite = null };
        await RefuseMalformedCheckpointAsync();
        malformedSource.InputEvaluation = malformedEvaluation with
        {
            Composite = malformedPass with { Prefix = [new("", null)] }
        };
        await RefuseMalformedCheckpointAsync();
        if (malformedPass.CompletedChild is { } malformedChild)
        {
            malformedSource.InputEvaluation = malformedEvaluation with
            {
                Composite = malformedPass with { CompletedChild = malformedChild with { Frame = originalSecond.Id } }
            };
            await RefuseMalformedCheckpointAsync();
        }
        Assert.Equal(callsBeforeMalformed, called);
        if (type == Types.Switch)
        {
            // A class that now reads its inputs in another order must not take a value saved for a different input.
            malformedSource.InputEvaluation = malformedEvaluation with
            {
                Composite = malformedPass with { Prefix = [new(SwitchActivity.ConditionInputKey("repair"), true)] }
            };
            var beforeRetry = trace.Count;
            var reordered = await DrainAsync(
                await waiting.DeliverMigratedAsync(Open(), workflow, malformed, Retry(malformedSource, "reordered")));
            Assert.DoesNotContain(reordered.Native.Frames.Values, frame => frame.Node == "second");
            Assert.Equal(["callback:second"], trace.Skip(beforeRetry).Where(entry => entry.EndsWith("second", StringComparison.Ordinal)));
            Assert.Equal(callsBeforeMalformed, called);
        }

        async Task RefuseMalformedCheckpointAsync()
        {
            var error = await Record.ExceptionAsync(() => waiting.DeliverMigratedAsync(Open(), workflow, malformed));
            Assert.Equal("Invalid native input evaluation ownership.", error?.Message);
        }

        var completedChild = originalSecond.InputEvaluation?.Composite?.CompletedChild;
        Assert.Equal(type is Types.Do or WhileAfterBody, completedChild is not null);
        var callsBeforeRefault = called.ToArray();
        waiting = await ApplyRetryAsync(waiting, originalSecond, "still-broken-second");
        var replacement = Assert.Single(waiting.Native.Frames.Values,
            frame => frame.Node == "second" && frame.Intervention is not null);
        Assert.NotEqual(originalSecond.Id, replacement.Id);
        Assert.NotEqual(originalSecond.Intervention!.Id, replacement.Intervention!.Id);
        Assert.Equal(completedChild?.Frame, replacement.InputEvaluation?.Composite?.CompletedChild?.Frame);
        Assert.Equal(originalSecond.InputEvaluation?.Id, replacement.InputEvaluation?.Id);
        Assert.Equal(completedChild is null ? null : "second-body", replacement.Results?["second-body"]?.GetValue<string>());
        Assert.Equal(callsBeforeRefault, called);
        inputs.Repair("second");
        waiting = await ApplyRetryAsync(waiting, replacement, "repair-second");
        Assert.Equal(pending["first"].Id, Assert.Single(waiting.Native.Frames.Values, frame => frame.Intervention is not null).Id);
        Assert.DoesNotContain("successor", called);
        var callsAfterRepair = called.ToArray();
        waiting = await ApplyRetryAsync(waiting, replacement, "repair-second");
        waiting = await ApplyRetryAsync(waiting, originalSecond, "stale-second");
        Assert.Equal(callsAfterRepair, called);
        Assert.Equal(pending["first"].Id, Assert.Single(waiting.Native.Frames.Values, frame => frame.Intervention is not null).Id);
        inputs.Repair("first");
        var finished = await ApplyRetryAsync(waiting, pending["first"], "repair-first");
        Assert.Equal(Contract.ActorStatus.Finished, finished.Status);
        foreach (var node in new[] { "first-body", "second-body", "valid-body", "successor" })
            Assert.Equal(1, called.Count(item => item == node));
        if (type == Types.Switch)
            foreach (var id in new[] { "first", "second", "valid" })
            {
                Assert.Equal(1, trace.Count(entry => entry == "binding:prefix-" + id));
                Assert.Equal(1, called.Count(item => item == id + "-prefix"));
            }

        async Task<NativeTurn> ApplyRetryAsync(NativeTurn turn, Native.Frame source, string operation) =>
            await DrainAsync(await turn.DeliverAsync(Open(), Retry(source, operation)));

        async Task<NativeTurn> DrainAsync(NativeTurn turn)
        {
            for (var pass = 0; pass < 48 && turn.Sent.Any(message => message.Message.Kind == Native.NativeKinds.Continue); pass++)
                turn = await turn.ResumeAsync(Open());
            Assert.DoesNotContain(turn.Sent, message => message.Message.Kind == Native.NativeKinds.Continue);
            return turn;
        }

        ExecutableNode Decision(string id)
        {
            var body = Leaf(id + "-body", background: false);
            var condition = Expression("Condition", "JavaScript", id, "Boolean");
            switch (type)
            {
                case Types.If:
                    return Node(id, Types.If, [condition], Structure(IfActivity.StructureKind, new { then = body.ExecutableNodeId }),
                        [Slot(IfActivity.ThenSlotName, body)]);
                case Types.Switch or SwitchFirst:
                    var prefix = Leaf(id + "-prefix", background: false);
                    var prefixKey = SwitchActivity.ConditionInputKey("prefix");
                    var repairKey = SwitchActivity.ConditionInputKey("repair");
                    return Node(id, Types.Switch,
                        [Expression(prefixKey, "JavaScript", "prefix-" + id, "Boolean"), Expression(repairKey, "JavaScript", id, "Boolean")],
                        Structure(SwitchActivity.StructureKind,
                            new SwitchExecutableStructure([
                                new("Prefix", prefix.ExecutableNodeId) { ConditionInputKey = prefixKey },
                                new("Repair", body.ExecutableNodeId) { ConditionInputKey = repairKey }
                            ], null, type == SwitchFirst ? SwitchModes.MatchFirst : SwitchModes.MatchAny),
                            SwitchActivity.StructureSchemaVersion),
                        [Slot(SwitchActivity.CaseSlotName("Prefix"), prefix), Slot(SwitchActivity.CaseSlotName("Repair"), body)],
                        version: "4.2.0");
                case Types.For:
                    return Node(id, Types.For, [Expression("Start", "JavaScript", id, "Int32"), Literal("End", 1, "Int32")],
                        Structure(ForActivity.StructureKind, new { body = body.ExecutableNodeId }), [Slot(ForActivity.BodySlotName, body)]);
                case Types.While or WhileAfterBody:
                    return Node(id, Types.While, [condition], Structure(WhileActivity.StructureKind, new { body = body.ExecutableNodeId }),
                        [Slot(WhileActivity.BodySlotName, body)]);
                case Types.ForEach:
                    return Node(id, Types.ForEach, [Expression("Collection", "JavaScript", id, "Object")],
                        Structure(ForEachActivity.StructureKind, new { body = body.ExecutableNodeId }),
                        [Slot(ForEachActivity.BodySlotName, body)]);
                case Types.Do:
                    return Node(id, Types.Do, [condition], Structure(DoActivity.StructureKind, new { body = body.ExecutableNodeId }),
                        [Slot(DoActivity.BodySlotName, body)]);
                default:
                    throw new ArgumentOutOfRangeException(nameof(type));
            }
        }
    }

    /// <summary>A retry keeps the faulted loop pass it replaces, and hands on the results of the steps that ran in it.</summary>
    [Fact]
    public async Task A_retry_keeps_a_storage_drivers_value_of_the_faulted_pass_out_of_every_checkpoint()
    {
        const string canary = "canary-7141";
        using var services = RegisteredParallelTests.Host.BuildServices(collection =>
            Activities.ActivityServiceCollectionExtensions.AddActivity<RetryableItems>(collection));
        var body = Leaf("second-body", background: false);
        var item = Node("second", Types.Do, [Expression("Condition", "JavaScript", "second", "Boolean")],
            Structure(DoActivity.StructureKind, new { body = "second-body" }), [Slot(DoActivity.BodySlotName, body)]);
        var workflow = NativeExecutableMapper.Map(
            Executable(Sequence("root", Node("items", "Tests.RetryableItems", descriptorType: Activities.ActivityRegistry.CatalogConsumer, slots: [Slot("Items", item)]))),
            KernelHostCapabilities.All, null, activityRegistry: services.GetRequiredService<Activities.IActivityRegistry>());
        workflow.Nodes["second-body"].ResultStorage[""] = Native.NativeValueStorage.In(RememberingStorageDriver.Key);
        var inputs = new CompositeBindingProbe(Types.Do, fail: true, failWithNull: false, ["body:second-body"]);
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            Expressions = inputs,
            RepeatableRegisteredInputs = true,
            ValueStorage = new HostValueStorage(new RuntimeDurableValueStorageDriverRegistry([new RememberingStorageDriver()])),
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>()),
            RunRegisteredLeaf = (_, _) => ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Complete, canary, Outcome: "Done"))
        });

        var turn = await FinishBurstAsync(await NativeTurn.StartAsync(model, workflow));
        var faulted = Faulted();
        turn = await FinishBurstAsync(await turn.DeliverAsync(model, Retry(faulted, "still-broken")));

        var successor = Faulted();
        Assert.NotEqual(faulted.Id, successor.Id);
        Assert.Equal([$"p:{successor.Id}/second-body/"], turn.Native.StoredValues!.Keys);
        inputs.Repair("second");
        turn = await FinishBurstAsync(await turn.DeliverAsync(model, Retry(successor, "repaired")));
        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Null(turn.Native.StoredValues);

        Native.Frame Faulted() => Assert.Single(turn.Native.Frames.Values, frame => frame.Intervention is not null);

        async Task<NativeTurn> FinishBurstAsync(NativeTurn next)
        {
            AssertKeptOut(next);
            while (next.Sent.Any(message => message.Message.Kind == Native.NativeKinds.Continue))
                AssertKeptOut(next = await next.ResumeAsync(model));
            return next;
        }

        void AssertKeptOut(NativeTurn next) => Assert.DoesNotContain(canary, JsonSerializer.Serialize(
            next.Native.Frames.Values.Concat(next.Native.Retries?.Values.Select(retry => retry.Source) ?? []).Select(frame => frame.Results)), StringComparison.Ordinal);
    }

    private sealed class CompositeBindingProbe(string activity, bool fail, bool failWithNull, List<string> trace) : Native.INativeExpressions, Native.INativeExpressionSession
    {
        private readonly HashSet<string> _faulted = fail ? ["first", "second"] : [];

        public void Repair(string item) => Assert.True(_faulted.Remove(item));
        public Native.INativeExpressionSession Open(CancellationToken cancellationToken) => this;

        public JsonNode? Evaluate(Native.HostExpression expression, IReadOnlyDictionary<string, JsonNode?> parameters,
            IReadOnlyDictionary<string, JsonNode?> variables)
        {
            trace.Add("binding:" + expression.Text);
            if (expression.Text.StartsWith("prefix-", StringComparison.Ordinal))
                return JsonValue.Create(trace.Count(entry => entry == "binding:" + expression.Text) == 1);

            var bodyCompleted = trace.Contains("body:" + expression.Text + "-body");
            if (_faulted.Contains(expression.Text) && (activity != WhileAfterBody || bodyCompleted))
                return failWithNull ? null : throw new Native.NativeExpressionException("Input unavailable.");
            return activity switch
            {
                Types.For => JsonValue.Create(0),
                Types.ForEach => new JsonArray(1),
                Types.Do => JsonValue.Create(false),
                Types.While or WhileAfterBody => JsonValue.Create(!bodyCompleted),
                _ => JsonValue.Create(true)
            };
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData(false, false, true, true)]
    [InlineData(false, true, true, true)]
    [InlineData(true, false, true, true)]
    [InlineData(true, true, true, true)]
    [InlineData(true, false, false, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, true, false)]
    public async Task A_failed_input_evaluation_keeps_its_item_pending_before_activity_entry(
        bool failInputs, bool continueWithIncidents, bool repeatableBindings, bool selective)
    {
        using var services = RegisteredParallelTests.Host.BuildServices(collection =>
        {
            Activities.ActivityServiceCollectionExtensions.AddActivity<RetryableItems>(collection);
            Activities.ActivityServiceCollectionExtensions.AddActivity<BoundBackgroundItem>(collection);
        });
        var then = Node("choose", Types.If, [Literal("Condition", true, "Boolean")],
            Structure(IfActivity.StructureKind, new { then = "first" }), [Slot(IfActivity.ThenSlotName, BoundItem("first"))]);
        ExecutableNode[] children = [BoundItem("second"), BoundItem("valid"), then];
        var items = selective
            ? Node("items", "Tests.RetryableItems", descriptorType: Activities.ActivityRegistry.CatalogConsumer, slots: [Slot("Items", children)])
            : Sequence("items", children);
        var executable = ExecutableOf("bind-test", "bind-test", Sequence("root", items, Leaf("successor", background: false)),
            Variable("source", "source", 17, "Int32"));
        if (continueWithIncidents)
            executable = WithIncidentStrategy(executable, IncidentStrategyBuiltIns.ContinueWithIncidentsReference);
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null,
            activityRegistry: services.GetRequiredService<Activities.IActivityRegistry>());
        var inputs = new RepairableInputs(failInputs);
        var calls = new List<(string Node, int? Value, string EffectKey)>();
        var failBodyOnce = failInputs && repeatableBindings && selective;
        Native.NativeExecutionModel Open() => new(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            Expressions = inputs,
            RepeatableRegisteredInputs = repeatableBindings,
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>()),
            RunRegisteredLeaf = (call, _) =>
            {
                calls.Add((call.Node, call.Inputs["Value"]?.GetValue<int>(), call.EffectKey));
                if (call.Node == "first" && failBodyOnce)
                {
                    failBodyOnce = false;
                    return ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Fault, Fault: new("body.failed", "Retry the same inputs.")));
                }
                return ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Complete, Outcome: "Done"));
            }
        });

        var waiting = await FinishJobsAsync(await NativeTurn.StartAsync(Open(), workflow));
        if (!repeatableBindings || !selective)
        {
            Assert.Equal(continueWithIncidents ? Contract.ActorStatus.Finished : Contract.ActorStatus.Faulted, waiting.Status);
            Assert.DoesNotContain(waiting.Native.Frames.Values, frame => frame.Intervention is not null || frame.InputEvaluation is not null);
            Assert.Equal(14, ((Models.IExecutionModel)Open()).CheckpointVersion(waiting.Native));
            Assert.Equal(continueWithIncidents ? new[] { "valid", "successor" } : [], calls.Select(call => call.Node));
            return;
        }
        if (!failInputs)
        {
            Assert.Equal(Contract.ActorStatus.Finished, waiting.Status);
            Assert.Equal(["second", "valid", "first", "successor"], calls.Select(call => call.Node));
            Assert.Equal(["second", "valid", "first"], inputs.Reads);
            Assert.Equal(14, ((Models.IExecutionModel)Open()).CheckpointVersion(waiting.Native));
            return;
        }

        var pending = waiting.Native.Frames.Values.Where(frame => frame.Intervention is not null).ToDictionary(frame => frame.Node);
        Assert.True(waiting.Status == Contract.ActorStatus.Running && pending.Count == 2,
            $"Expected two pending input failures while the valid item finishes. Actual status={waiting.Status}, " +
            $"reason={waiting.SubStatus ?? "-"}, pending=[{string.Join(", ", pending.Keys)}], " +
            $"input evaluations=[{string.Join(", ", inputs.Reads)}], activity entries=[{string.Join(", ", calls)}].");
        Assert.Equal(["second", "valid", "first"], inputs.Reads);
        Assert.Equal("valid", Assert.Single(calls).Node);
        Assert.Equal("expression.failed", pending["first"].Intervention!.Fault.Code);
        Assert.Equal("expression.failed", pending["second"].Intervention!.Fault.Code);

        var original = pending["first"];
        var evaluation = Assert.IsType<Native.NativeInputEvaluation>(original.InputEvaluation);
        Assert.False(evaluation.Completed);
        Assert.Equal("True", original.Tag);
        Assert.Equal("w:/source", Assert.Single(original.VariableReads!).Key);
        Assert.Null(original.RecoveryInputs);
        VerifyCheckpointVersion(waiting.Native, Open());

        var nonselective = await waiting.DeliverAsync(Open(), Retry(original, "nonselective", requireSelective: false));
        Assert.Null(nonselective.Native.Retries);
        Assert.Equal(original.Id, PendingFirst(nonselective).Id);
        Assert.Contains(nonselective.Recorded, record => record.ValueKind == JsonValueKind.String &&
            record.GetString() == "recovery:nonselective:UnsupportedBoundary:");

        var stillBroken = await ApplyRetryAsync(await QueueRetryAsync(waiting, original, "still-broken"));
        var refaulted = PendingFirst(stillBroken);
        Assert.NotEqual(original.Id, refaulted.Id);
        Assert.Equal((original.Parent, original.Tag, original.LexicalScope, original.OperationKey),
            (refaulted.Parent, refaulted.Tag, refaulted.LexicalScope, refaulted.OperationKey));
        Assert.Equal(evaluation, refaulted.InputEvaluation);
        Assert.Equal(original.VariableReads, refaulted.VariableReads);
        Assert.Equal(pending["second"].Id, stillBroken.Native.Frames[pending["second"].Id].Id);
        Assert.Single(calls);

        var stale = await stillBroken.DeliverAsync(Open(), Retry(original, "stale"));
        Assert.DoesNotContain("stale", stale.Native.Retries!.Keys);
        Assert.Equal(refaulted.Id, PendingFirst(stale).Id);
        Assert.Single(calls);

        inputs.Repair("first");
        var queued = await QueueRetryAsync(stale, refaulted, "repair-first");
        var receipt = queued.Native.Retries!["repair-first"];
        var owed = Assert.Single(queued.Native.Agenda, work => work.Frame == receipt.Successor);
        Assert.Equal(evaluation, receipt.Source.InputEvaluation);
        Assert.Equal(original.VariableReads, receipt.Source.VariableReads);
        Assert.Null(owed.RecoveryInputs);
        Assert.Equal(original.OperationKey, owed.OperationKey);
        VerifyCheckpointVersion(queued.Native, Open());
        Assert.Single(calls);

        await RejectMalformedAsync(queued, checkpoint => checkpoint.Retries!["repair-first"].Source.InputEvaluation = evaluation with { Version = int.MaxValue },
            "Unsupported native input evaluation version.");
        await RejectMalformedAsync(queued, checkpoint => checkpoint.Retries!["repair-first"].Source.InputEvaluation = evaluation with { Version = 2 },
            "Invalid native input evaluation ownership.");
        await RejectMalformedAsync(queued, checkpoint => checkpoint.Retries!["repair-first"].Source.InputEvaluation = evaluation with { Id = "foreign" },
            "Invalid native input evaluation ownership.");
        await RejectMalformedAsync(queued, checkpoint => checkpoint.Retries!["repair-first"].Source.RecoveryInputs = new JsonObject(),
            "Invalid native input evaluation ownership.");
        await RejectMalformedAsync(queued, checkpoint => Assert.Single(checkpoint.Agenda, work => work.Frame == receipt.Successor).Tag = "False",
            "Invalid native successor work provenance.");

        var afterBodyFault = await ApplyRetryAsync(queued);
        var frozen = PendingFirst(afterBodyFault);
        Assert.Equal("body.failed", frozen.Intervention!.Fault.Code);
        Assert.Equal(evaluation with { Completed = true }, frozen.InputEvaluation);
        Assert.Equal(original.OperationKey, frozen.OperationKey);
        Assert.Equal(17, frozen.RecoveryInputs!["Value"]!.GetValue<int>());
        Assert.Equal(17, frozen.RecoveryInputs["Prefix"]!.GetValue<int>());
        Assert.Equal(("first", 17), (calls[1].Node, calls[1].Value));

        inputs.Override = 99;
        var bodyRetry = await QueueRetryAsync(afterBodyFault, frozen, "retry-body");
        var bodySource = bodyRetry.Native.Retries!["retry-body"].Source;
        Assert.Equal(frozen.InputEvaluation, bodySource.InputEvaluation);
        Assert.Equal(frozen.OperationKey, bodySource.OperationKey);
        Assert.Equal(frozen.VariableReads, bodySource.VariableReads);
        var afterFirst = await ApplyRetryAsync(bodyRetry);
        Assert.Equal(Contract.ActorStatus.Running, afterFirst.Status);
        Assert.Equal(pending["second"].Id, Assert.Single(afterFirst.Native.Frames.Values, frame => frame.Intervention is not null).Id);
        Assert.Equal(("first", 17), (calls[2].Node, calls[2].Value));
        Assert.Equal("instance-1/first/first=retry2/0", calls[1].EffectKey);
        Assert.Equal("instance-1/first/first=retry3/0", calls[2].EffectKey);
        Assert.Equal(["second", "valid", "first", "first", "first"], inputs.Reads);

        inputs.Repair("second");
        var finished = await ApplyRetryAsync(await QueueRetryAsync(afterFirst, pending["second"], "repair-second"));
        Assert.Equal(Contract.ActorStatus.Finished, finished.Status);
        Assert.Equal(["valid", "first", "first", "second", "successor"], calls.Select(call => call.Node));
        Assert.Equal(("second", 99), (calls[3].Node, calls[3].Value));
        Assert.Equal(["second", "valid", "first", "first", "first", "second"], inputs.Reads);

        async Task<NativeTurn> FinishJobsAsync(NativeTurn turn)
        {
            for (var jobs = 0; jobs < 6 && turn.Jobs.Count != 0; jobs++)
                turn = await turn.FinishJobsAsync(Open());
            Assert.Empty(turn.Jobs);
            return turn;
        }

        async Task<NativeTurn> QueueRetryAsync(NativeTurn turn, Native.Frame source, string operation)
        {
            var admitted = await turn.DeliverAsync(Open(), Retry(source, operation));
            Assert.Contains(operation, admitted.Native.Retries!.Keys);
            return admitted;
        }

        async Task<NativeTurn> ApplyRetryAsync(NativeTurn queued) => await FinishJobsAsync(await queued.ResumeAsync(Open()));

        async Task RejectMalformedAsync(NativeTurn turn, Action<Native.NativeState> corrupt, string expected)
        {
            var checkpoint = JsonSerializer.Deserialize<Native.NativeState>(JsonSerializer.Serialize(turn.Native))!;
            corrupt(checkpoint);
            var error = await Record.ExceptionAsync(() => turn.DeliverMigratedAsync(Open(), workflow, checkpoint));
            Assert.Equal(expected, error?.Message);
            Assert.Single(calls);
        }

        static Native.Frame PendingFirst(NativeTurn turn) =>
            Assert.Single(turn.Native.Frames.Values, frame => frame.Intervention is not null && frame.Node == "first");

        static ExecutableNode BoundItem(string node) =>
            Node(node, "Tests.BoundBackgroundItem",
                [Expression("Prefix", "JavaScript", "prefix", "Int32"), Expression("Value", "JavaScript", node, "Int32")],
                descriptorType: Activities.ActivityRegistry.CatalogConsumer);
    }

    private static void VerifyCheckpointVersion(Native.NativeState checkpoint, Native.NativeExecutionModel model,
        int expectedVersion = 15, string expectedRefusal = "Legacy native state contains unsupported input evaluation data.")
    {
        var version = ((Models.IExecutionModel)model).CheckpointVersion(checkpoint);
        Assert.Equal(expectedVersion, version);
        var error = Assert.Throws<InvalidOperationException>(() => model.UpgradeState(JsonSerializer.Serialize(checkpoint), version - 1));
        Assert.Equal(expectedRefusal, error.Message);

        var previousOwner = new WorkflowActor([new PreviousCheckpointReader(version - 1)]);
        var currentOwner = new WorkflowActor([model]);
        Contract.ActorHeader Header(int savedVersion) => new(new("instance-1"), WorkflowActor.ActorType, "tenant",
            Contract.ActorStatus.Running, null, null, null,
            JsonSerializer.Serialize(new { Model = model.Key, Workflow = "bind-test", Version = savedVersion }),
            new Dictionary<string, string>());
        Assert.True(previousOwner.Withholds(Header(version)));
        Assert.False(currentOwner.Withholds(Header(version)));
        Assert.False(previousOwner.Withholds(Header(version - 1)));
    }

    private sealed class PreviousCheckpointReader(int version) : Models.IExecutionModel
    {
        public string Key => Native.NativeExecutionModel.ModelKey;
        public Type StateType => typeof(Native.NativeState);
        public int StateVersion => version;
        public object CreateState(Models.WorkflowStart start) => throw new NotSupportedException();
        public object UpgradeState(string state, int fromVersion) => throw new NotSupportedException();
        public ValueTask TurnAsync(Models.ITurn turn, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Contract.RestorePlan RestoreWaits(Models.InstanceInfo instance, object state) => throw new NotSupportedException();
        public long TerminalGrowth(Models.InstanceInfo instance, object state) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(true, "then", "True", true, false)]
    [InlineData(false, "else", "False", true, false)]
    [InlineData(false, "else", "False", true, true)]
    [InlineData(true, "then", "True", false, false)]
    public async Task A_background_fault_in_the_selected_if_branch_obeys_selective_retry(
        bool condition, string selected, string outcome, bool selective, bool continueWithIncidents)
    {
        using var services = RegisteredParallelTests.Host.BuildServices(collection =>
        {
            Activities.ActivityServiceCollectionExtensions.AddActivity<RetryableItems>(collection);
            Activities.ActivityServiceCollectionExtensions.AddActivity<BackgroundItem>(collection);
        });
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        var decision = Node("choose", Types.If, [Expression("Condition", "JavaScript", "chooseBranch()", "Boolean")],
            Structure(IfActivity.StructureKind, new { then = "then", @else = "else" }),
            [Slot(IfActivity.ThenSlotName, Leaf("then", background: true)), Slot(IfActivity.ElseSlotName, Leaf("else", background: true))]);
        var items = Node("items", "Tests.RetryableItems", descriptorType: Activities.ActivityRegistry.CatalogConsumer,
            slots: [Slot("Items", Leaf("healthy", background: false), decision)]);
        var executable = Executable(Sequence("root", selective ? items : decision,
            Leaf("successor", background: false), SetOutput("after", "completed", Literal("value", true, "Boolean"))));
        if (continueWithIncidents)
            executable = WithIncidentStrategy(executable, IncidentStrategyBuiltIns.ContinueWithIncidentsReference);
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry);
        Assert.False(workflow.InterventionRequested);
        var expression = new BranchExpression(condition);
        var calls = new List<string>();
        var repaired = false;
        Native.NativeExecutionModel Open() => new(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            Expressions = expression,
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>()),
            RunRegisteredLeaf = (call, _) =>
            {
                calls.Add(call.Node);
                return ValueTask.FromResult(call.Node is "healthy" or "successor" || repaired
                    ? new Native.Transition(Native.TransitionKind.Complete, Outcome: "Done")
                    : new Native.Transition(Native.TransitionKind.Fault, Fault: new("item.failed", "Repair this item.")));
            }
        });

        var started = await NativeTurn.StartAsync(Open(), workflow);
        Assert.Single(started.Jobs);
        var waiting = await started.FinishJobsAsync(Open());
        if (!selective)
        {
            Assert.Equal(Contract.ActorStatus.Faulted, waiting.Status);
            Assert.Equal("item.failed", waiting.SubStatus);
            Assert.DoesNotContain(waiting.Native.Frames.Values, frame => frame.Intervention is not null);
            Assert.Equal([selected], calls);
            return;
        }

        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        var original = Assert.Single(waiting.Native.Frames.Values, frame => frame.Intervention is not null);
        Assert.Equal((selected, outcome), (original.Node, original.Tag));
        Assert.Equal(["healthy", selected], calls);
        expression.Value = !condition;

        var refaulted = await RetryAndFinishAsync(waiting, original, "still-broken");
        Assert.Equal(Contract.ActorStatus.Running, refaulted.Status);
        var successor = Assert.Single(refaulted.Native.Frames.Values, frame => frame.Intervention is not null);
        Assert.NotEqual(original.Id, successor.Id);
        Assert.Equal((original.Node, original.Tag, original.Parent), (successor.Node, successor.Tag, successor.Parent));
        Assert.Equal(["healthy", selected, selected], calls);

        var stale = await refaulted.DeliverAsync(Open(), Retry(original, "stale"));
        Assert.Empty(stale.Jobs);
        Assert.Equal(successor.Id, Assert.Single(stale.Native.Frames.Values, frame => frame.Intervention is not null).Id);
        Assert.Single(stale.Native.Retries!);
        Assert.Contains(stale.Recorded, record => record.ValueKind == JsonValueKind.String &&
            record.GetString()!.Contains("NotEligible", StringComparison.Ordinal));
        Assert.Equal(["healthy", selected, selected], calls);

        repaired = true;
        var finished = await RetryAndFinishAsync(stale, successor, "repaired");
        Assert.Equal(Contract.ActorStatus.Finished, finished.Status);
        Assert.True(finished.Output?["completed"]?.GetValue<bool>());
        Assert.Equal(["healthy", selected, selected, selected, "successor"], calls);
        Assert.Equal(1, expression.Reads);

        async Task<NativeTurn> RetryAndFinishAsync(NativeTurn source, Native.Frame frame, string operation)
        {
            var admitted = await source.DeliverAsync(Open(), Retry(frame, operation));
            var running = await admitted.ResumeAsync(Open());
            Assert.Single(running.Jobs);
            return await running.FinishJobsAsync(Open());
        }
    }

    [Theory]
    [InlineData(SwitchModes.MatchFirst, true, "Repair", true)]
    [InlineData(SwitchModes.MatchFirst, false, "Default", true)]
    [InlineData(SwitchModes.MatchAny, true, "Repair|Healthy", true)]
    [InlineData(SwitchModes.MatchFirst, false, "Default", false)]
    public async Task A_background_fault_in_a_selected_switch_branch_obeys_selective_retry(
        string mode, bool matches, string selection, bool selective)
    {
        using var services = RegisteredParallelTests.Host.BuildServices(collection =>
        {
            Activities.ActivityServiceCollectionExtensions.AddActivity<RetryableItems>(collection);
            Activities.ActivityServiceCollectionExtensions.AddActivity<BackgroundItem>(collection);
        });
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        var repairKey = SwitchActivity.ConditionInputKey("repair");
        var healthyKey = SwitchActivity.ConditionInputKey("healthy");
        var decision = Node("choose", Types.Switch,
            [Expression(repairKey, "JavaScript", "chooseBranch()", "Boolean"),
                Expression(healthyKey, "JavaScript", "chooseBranch()", "Boolean")],
            Structure(SwitchActivity.StructureKind, new SwitchExecutableStructure(
                [new("Repair", "case-body") { ConditionInputKey = repairKey },
                    new("Healthy", "healthy") { ConditionInputKey = healthyKey }], "fallback", mode), SwitchActivity.StructureSchemaVersion),
            [Slot(SwitchActivity.CaseSlotName("Repair"), Leaf("case-body", background: true)),
                Slot(SwitchActivity.CaseSlotName("Healthy"), Leaf("healthy", background: false)),
                Slot(SwitchActivity.DefaultSlotName, Leaf("fallback", background: true))], version: "4.2.0");
        var observer = Node("observer", "Tests.ObserveOutcomes", descriptorType: Activities.ActivityRegistry.CatalogConsumer,
            slots: [Slot("Steps", decision)]);
        var items = Node("items", "Tests.RetryableItems", descriptorType: Activities.ActivityRegistry.CatalogConsumer,
            slots: [Slot("Items", observer)]);
        var executable = Executable(Sequence("root", selective ? items : observer, Leaf("successor", background: false)));
        if (mode == SwitchModes.MatchAny)
            executable = WithIncidentStrategy(executable, IncidentStrategyBuiltIns.ContinueWithIncidentsReference);
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry);
        Assert.False(workflow.InterventionRequested);
        var expression = new BranchExpression(matches);
        var calls = new List<string>();
        var failed = matches ? "case-body" : "fallback";
        var repaired = false;
        Native.NativeExecutionModel Open() => new(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            Expressions = expression,
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>()),
            RunRegisteredLeaf = (call, _) =>
            {
                calls.Add(call.Node);
                return ValueTask.FromResult(call.Node != failed || repaired
                    ? new Native.Transition(Native.TransitionKind.Complete, Outcome: "Done")
                    : new Native.Transition(Native.TransitionKind.Fault, Fault: new("item.failed", "Repair this item.")));
            }
        });

        var started = await NativeTurn.StartAsync(Open(), workflow);
        Assert.Single(started.Jobs);
        var waiting = await started.FinishJobsAsync(Open());
        if (!selective)
        {
            Assert.Equal(Contract.ActorStatus.Faulted, waiting.Status);
            Assert.Equal("item.failed", waiting.SubStatus);
            Assert.DoesNotContain(waiting.Native.Frames.Values, frame => frame.Intervention is not null);
            Assert.Equal([failed], calls);
            return;
        }

        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        var original = Assert.Single(waiting.Native.Frames.Values, frame => frame.Intervention is not null);
        Assert.Equal(failed, original.Node);
        Assert.Null(original.Tag);
        var selectedState = waiting.Native.Frames[original.Parent!].State;
        Assert.NotNull(selectedState);
        Assert.Equal(new[] { failed }, selectedState["state"]!["pending"]!.Deserialize<string[]>());
        string[] initialCalls = mode == SwitchModes.MatchAny ? ["healthy", failed] : [failed];
        Assert.Equal(initialCalls, calls);
        var reads = mode == SwitchModes.MatchFirst && matches ? 1 : 2;
        Assert.Equal(reads, expression.Reads);
        expression.Value = !matches;

        var retry = await waiting.DeliverAsync(Open(), Retry(original, "repair-case"));
        var running = await retry.ResumeAsync(Open());
        Assert.Single(running.Jobs);
        var replacement = Assert.Single(running.Native.Frames.Values, frame => frame.RetrySource == original.Id);
        Assert.NotEqual(original.Id, replacement.Id);
        Assert.Equal((original.Node, original.Parent, original.Tag), (replacement.Node, replacement.Parent, replacement.Tag));
        Assert.True(JsonNode.DeepEquals(selectedState, running.Native.Frames[replacement.Parent!].State));

        repaired = true;
        var finished = await running.FinishJobsAsync(Open());
        Assert.Equal(Contract.ActorStatus.Finished, finished.Status);
        Assert.Equal(selection, finished.Native.Results["observer"]!["selection"]!.GetValue<string>());
        Assert.Equal([.. initialCalls, failed, "successor"], calls);
        Assert.Equal(reads, expression.Reads);
    }

    [Theory]
    [InlineData(Types.For, "-2", "-1", 0, true, false)]
    [InlineData(Types.For, "-2", "-1", 0, true, true)]
    [InlineData(Types.Do, "1", "2", 1, true, false)]
    [InlineData(Types.Do, "1", "2", 1, true, true)]
    [InlineData(Types.While, "1", "2", 2, true, false)]
    [InlineData(Types.While, "1", "2", 2, true, true)]
    [InlineData(Types.While, "1", "2", 2, false, false)]
    public async Task A_background_fault_in_a_loop_pass_obeys_selective_retry(
        string type, string firstTag, string pendingTag, int conditionReads, bool selective, bool continueWithIncidents)
    {
        using var services = RegisteredParallelTests.Host.BuildServices(collection =>
        {
            Activities.ActivityServiceCollectionExtensions.AddActivity<RetryableItems>(collection);
            Activities.ActivityServiceCollectionExtensions.AddActivity<BackgroundItem>(collection);
        });
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        var (structure, slot) = type switch
        {
            Types.For => (ForActivity.StructureKind, ForActivity.BodySlotName),
            Types.Do => (DoActivity.StructureKind, DoActivity.BodySlotName),
            Types.While => (WhileActivity.StructureKind, WhileActivity.BodySlotName),
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
        RuntimeInputBinding[] inputs = type == Types.For
            ? [Literal("Start", -2, "Int32"), Literal("End", 0, "Int32")]
            : [Expression("Condition", "JavaScript", "chooseBranch()", "Boolean")];
        var loop = Node("loop", type, inputs, Structure(structure, new { body = "body" }), [Slot(slot, Leaf("body", background: true))]);
        var items = Node("items", "Tests.RetryableItems", descriptorType: Activities.ActivityRegistry.CatalogConsumer,
            slots: [Slot("Items", loop)]);
        var executable = Executable(Sequence("root", selective ? items : loop, Leaf("successor", background: false)));
        if (continueWithIncidents)
            executable = WithIncidentStrategy(executable, IncidentStrategyBuiltIns.ContinueWithIncidentsReference);
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry);
        Assert.False(workflow.InterventionRequested);
        var expression = new BranchExpression(true);
        var calls = new List<string>();
        var repaired = false;
        Native.NativeExecutionModel Open() => new(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            Expressions = expression,
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>()),
            RunRegisteredLeaf = (call, _) =>
            {
                calls.Add(call.Node);
                return ValueTask.FromResult(calls.Count == 1 || repaired
                    ? new Native.Transition(Native.TransitionKind.Complete, Outcome: "Done")
                    : new Native.Transition(Native.TransitionKind.Fault, Fault: new("item.failed", "Repair this item.")));
            }
        });

        var started = await NativeTurn.StartAsync(Open(), workflow);
        Assert.Single(started.Jobs);
        Assert.Equal(firstTag, Assert.Single(started.Native.Frames.Values, frame => frame.Node == "body").Tag);
        var next = await started.FinishJobsAsync(Open());
        Assert.Single(next.Jobs);
        Assert.Equal(pendingTag, Assert.Single(next.Native.Frames.Values, frame => frame.Node == "body").Tag);
        var waiting = await next.FinishJobsAsync(Open());
        if (!selective)
        {
            Assert.Equal(Contract.ActorStatus.Faulted, waiting.Status);
            Assert.Equal("item.failed", waiting.SubStatus);
            Assert.DoesNotContain(waiting.Native.Frames.Values, frame => frame.Intervention is not null);
            Assert.Equal(["body", "body"], calls);
            return;
        }

        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        var original = Assert.Single(waiting.Native.Frames.Values, frame => frame.Intervention is not null);
        Assert.Equal(pendingTag, original.Tag);
        Assert.Equal(["body", "body"], calls);
        Assert.Equal(conditionReads, expression.Reads);
        expression.Value = false;

        var refaulted = await RetryAndFinishAsync(waiting, original, "still-broken");
        Assert.Equal(Contract.ActorStatus.Running, refaulted.Status);
        var replacement = Assert.Single(refaulted.Native.Frames.Values, frame => frame.Intervention is not null);
        Assert.NotEqual(original.Id, replacement.Id);
        Assert.Equal((original.Node, original.Parent, original.Tag, original.OperationKey),
            (replacement.Node, replacement.Parent, replacement.Tag, replacement.OperationKey));
        Assert.True(JsonNode.DeepEquals(waiting.Native.Frames[original.Parent!].State, refaulted.Native.Frames[replacement.Parent!].State));
        if (type == Types.For)
        {
            var index = Assert.Single(replacement.Scope!);
            Assert.Equal(IterationVariableNames.Store("loop", ForActivity.IndexVariableName), index.Key);
            Assert.Equal(-1, index.Value!.GetValue<int>());
        }
        else
            Assert.Null(replacement.Scope);
        Assert.Equal(conditionReads, expression.Reads);

        var stale = await refaulted.DeliverAsync(Open(), Retry(original, "stale"));
        Assert.Empty(stale.Jobs);
        Assert.Equal(replacement.Id, Assert.Single(stale.Native.Frames.Values, frame => frame.Intervention is not null).Id);
        Assert.Contains(stale.Recorded, record => record.ValueKind == JsonValueKind.String &&
            record.GetString()!.Contains("NotEligible", StringComparison.Ordinal));
        Assert.Equal(["body", "body", "body"], calls);
        Assert.Equal(conditionReads, expression.Reads);

        repaired = true;
        var finished = await RetryAndFinishAsync(stale, replacement, "repaired");
        Assert.Equal(Contract.ActorStatus.Finished, finished.Status);
        Assert.Equal(["body", "body", "body", "body", "successor"], calls);
        Assert.Equal(type == Types.For ? 0 : conditionReads + 1, expression.Reads);

        async Task<NativeTurn> RetryAndFinishAsync(NativeTurn source, Native.Frame frame, string operation)
        {
            var admitted = await source.DeliverAsync(Open(), Retry(frame, operation));
            var running = await admitted.ResumeAsync(Open());
            Assert.Single(running.Jobs);
            return await running.FinishJobsAsync(Open());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rescheduling_one_faulted_item_preserves_siblings_and_the_batches_remaining_obligation(
        bool background)
    {
        using var services = RegisteredParallelTests.Host.BuildServices(
            collection =>
            {
                Activities.ActivityServiceCollectionExtensions.AddActivity<RetryableItems>(collection);
                Activities.ActivityServiceCollectionExtensions.AddActivity<BackgroundItem>(collection);
            });
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        var items = Node("items", "Tests.RetryableItems", descriptorType: Activities.ActivityRegistry.CatalogConsumer,
            slots: [Slot("Items", Leaf("a", background), Leaf("b", background),
                Leaf("c", background))]);
        var executable = Executable(Sequence("root", items, SetOutput("after", "completed", Literal("value", true, "Boolean"))));
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry);
        var calls = new List<string>();
        var repaired = new HashSet<string>(StringComparer.Ordinal) { "c" };
        Native.NativeExecutionModel Open() => new(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>()),
            RunRegisteredLeaf = (call, _) =>
            {
                calls.Add(call.Node);
                return ValueTask.FromResult(repaired.Contains(call.Node)
                    ? new Native.Transition(Native.TransitionKind.Complete, Outcome: "Done")
                    : new Native.Transition(Native.TransitionKind.Fault, Fault: new("item.failed", "Repair this item.")));
            }
        });

        var firstTurn = await NativeTurn.StartAsync(Open(), workflow);
        Assert.Equal(background ? 3 : 0, firstTurn.Jobs.Count);

        string[] firstCalls = ["a", "b", "c"];
        var waiting = await FinishJobs(firstTurn);
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        Assert.Equal(firstCalls, calls);
        var pending = waiting.Native.Frames.Values.Where(frame => frame.Intervention is not null).ToDictionary(frame => frame.Node);
        Assert.Equal(["a", "b"], pending.Keys.Order(StringComparer.Ordinal));

        repaired.Add("a");
        var first = await waiting.DeliverAsync(Open(), Retry(pending["a"], "repair-a"));
        var afterFirst = await FinishJobs(await first.ResumeAsync(Open()));
        Assert.Equal(Contract.ActorStatus.Running, afterFirst.Status);
        Assert.Equal("b", Assert.Single(afterFirst.Native.Frames.Values, frame => frame.Intervention is not null).Node);
        Assert.Equal([.. firstCalls, "a"], calls);

        repaired.Add("b");
        var last = await afterFirst.DeliverAsync(Open(), Retry(pending["a"], "already-repaired"), Retry(pending["b"], "repair-b"));
        var completed = await FinishJobs(await last.ResumeAsync(Open()));
        Assert.Equal(Contract.ActorStatus.Finished, completed.Status);
        Assert.True(completed.Output?["completed"]?.GetValue<bool>());
        Assert.Equal([.. firstCalls, "a", "b"], calls);
        Assert.Equal(2, completed.Native.Retries?.Count);

        async Task<NativeTurn> FinishJobs(NativeTurn scheduled)
        {
            for (var remaining = 3; scheduled.Jobs.Count > 0; remaining--)
            {
                Assert.True(remaining > 0);
                scheduled = await scheduled.FinishJobsAsync(Open());
            }
            return scheduled;
        }
    }

    [Fact]
    public async Task Rehydrated_intervention_refuses_a_retry_before_copying_its_original_inputs()
    {
        using var services = RegisteredParallelTests.Host.BuildServices(
            collection => Activities.ActivityServiceCollectionExtensions.AddActivity<RetryableItems>(collection));
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        var executable = Executable(Node("items", "Tests.RetryableItems", descriptorType: Activities.ActivityRegistry.CatalogConsumer,
            slots: [Slot("Items", Leaf("denied", background: false))]));
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry);
        var calls = 0;
        var options = new FixtureNativeOptions
        {
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>()),
            RunRegisteredLeaf = (_, _) =>
            {
                calls++;
                return ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Fault,
                    Fault: new("item.failed", "Repair this item.")));
            }
        };
        Native.NativeExecutionModel Open(Native.Workflow candidate) => new(new Native.WorkflowRegistry().Add(candidate), options);
        var waiting = await NativeTurn.StartAsync(Open(workflow), workflow);
        var source = Assert.Single(waiting.Native.Frames.Values, frame => frame.Intervention is not null);
        Assert.NotNull(source.RecoveryInputs);

        var registrations = registry.All.Select(registration => registration.Descriptor.Type == "Tests.Leaf"
            ? new Activities.ActivityRegistration(registration.Descriptor, registration.Create, registration.Unavailable, registration.KeyPrefix)
            {
                BeforeExecution = new(_ => new("item.refused", "The installed input policy refuses this item."))
            }
            : registration);
        var reopened = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null,
            activityRegistry: new Activities.ActivityRegistry(registrations));
        var retry = await waiting.DeliverAsync(Open(reopened), Retry(source, "reopen"));
        Assert.Equal(Contract.ActorStatus.Running, retry.Status);
        Assert.Equal(1, calls);
        Assert.True(retry.Native.Retries is null or { Count: 0 });
        Assert.Empty(retry.Native.Agenda);
        Assert.Contains(retry.Recorded, record => record.ValueKind == JsonValueKind.String &&
            record.GetString()!.Contains("NotEligible", StringComparison.Ordinal));
        var unchanged = Assert.Single(retry.Native.Frames.Values, frame => frame.Intervention is not null);
        Assert.Equal(source.Id, unchanged.Id);
        Assert.Equal(source.RecoveryInputs.ToJsonString(), unchanged.RecoveryInputs?.ToJsonString());
    }

    private static Elsa.Workflows.Runtime.Core.Models.ExecutableNode Leaf(string node, bool background) =>
        Node(node, background ? "Tests.BackgroundItem" : "Tests.Leaf", descriptorType: Activities.ActivityRegistry.CatalogConsumer);

    private static Contract.Message Retry(Native.Frame source, string operation, bool requireSelective = true) =>
        new(operation, Native.NativeRetry.Kind, JsonSerializer.Serialize(
            new Native.NativeRetry(operation, source.Id, source.Intervention!.Id, "operator repaired the item") { RequireSelective = requireSelective }));

    private sealed class BranchExpression(bool value) : Native.INativeExpressions, Native.INativeExpressionSession
    {
        public bool Value { get; set; } = value;
        public int Reads { get; private set; }

        public Native.INativeExpressionSession Open(CancellationToken cancellationToken) => this;

        public JsonNode? Evaluate(Native.HostExpression expression, IReadOnlyDictionary<string, JsonNode?> parameters,
            IReadOnlyDictionary<string, JsonNode?> variables)
        {
            Assert.Equal("chooseBranch()", expression.Text);
            Reads++;
            return JsonValue.Create(Value);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Activities.Activity("Tests.RetryableItems"), Activities.Version("1.0.0"), Activities.ActivityOutcome("Done")]
    [Activities.ActivityChildSlot("Items", "items", "Items", Activities.ActivityChildSlotCardinalities.Many)]
    public sealed class RetryableItems : Activities.CompositeActivity
    {
        public override void Execute(Activities.CompositeContext context)
        {
            var children = context.Children("Items");
            context.SetState(children.Count);
            foreach (var child in children)
                context.ScheduleForRetry(child, variables: new Dictionary<string, JsonElement> { ["item"] = JsonSerializer.SerializeToElement(child) });
        }

        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child)
        {
            var remaining = context.GetState<int>() - 1;
            if (remaining == 0) context.Complete();
            else context.SetState(remaining);
        }

        public override JsonElement? PrepareRetry(JsonElement? state, Activities.ChildActivation child) => state;
    }

    [Activities.Activity("Tests.BackgroundItem"), Activities.Version("1.0.0"), Activities.ActivityOutcome("Done")]
    [Activities.Background]
    public sealed class BackgroundItem : Activities.IActivity
    {
        public ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context) =>
            throw new InvalidOperationException("The fixture invoker supplies this background step's result.");
    }

    [Activities.Activity("Tests.BoundBackgroundItem"), Activities.Version("1.0.0"), Activities.ActivityOutcome("Done")]
    [Activities.Background]
    public sealed class BoundBackgroundItem : Activities.IActivity
    {
        [Activities.ActivityInput] public int Prefix { get; set; }
        [Activities.ActivityInput] public int Value { get; set; }

        public ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context) =>
            throw new InvalidOperationException("The fixture invoker records body entry.");
    }

    private sealed class RepairableInputs(bool failInputs) : Native.INativeExpressions, Native.INativeExpressionSession
    {
        private readonly HashSet<string> _failed = failInputs ? ["first", "second"] : [];
        public List<string> Reads { get; } = [];
        public int? Override { get; set; }

        public void Repair(string item) => Assert.True(_failed.Remove(item));
        public Native.INativeExpressionSession Open(CancellationToken cancellationToken) => this;

        public JsonNode? Evaluate(Native.HostExpression expression, IReadOnlyDictionary<string, JsonNode?> parameters,
            IReadOnlyDictionary<string, JsonNode?> variables)
        {
            if (expression.Text == "prefix") return variables["source"];
            Reads.Add(expression.Text);
            if (_failed.Contains(expression.Text)) throw new Native.NativeExpressionException("Input unavailable.");
            return Override is { } updated ? JsonValue.Create(updated) : variables["source"];
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
