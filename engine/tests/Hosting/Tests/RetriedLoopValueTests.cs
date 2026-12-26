using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Services.Values;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;
using Contract = Elsa.Workflows.Engine.Contracts;
using DoActivity = Elsa.Activities.Do.Activities.Do;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>
/// #7141: a loop whose condition fails after its body completed waits for an operator to retry it. What the body returned
/// stays out of that saved wait, and out of the record of each earlier attempt, when the run's own state does not keep it.
/// </summary>
public sealed class RetriedLoopValueTests
{
    private const string Canary = "canary-7141";

    [Theory]
    [InlineData(RememberingStorageDriver.Key)]
    [InlineData(WellKnownRuntimeDurableValueStorageDrivers.Memory)]
    public async Task A_loop_that_waits_for_a_retry_saves_nothing_its_body_returned(string driver)
    {
        using var services = RegisteredParallelTests.Host.BuildServices(collection => collection.AddActivity<SelectiveItemRetryTests.RetryableItems>());
        var body = Node("body", "Tests.Leaf", captures: [Capture("$result", "Card")], descriptorType: ActivityRegistry.CatalogConsumer);
        var loop = Node("loop", Types.Do, [Expression("Condition", "JavaScript", "condition", "Boolean")],
            Structure(DoActivity.StructureKind, new { body = body.ExecutableNodeId }), [Slot(DoActivity.BodySlotName, body)]);
        var items = Node("items", "Tests.RetryableItems", descriptorType: ActivityRegistry.CatalogConsumer, slots: [Slot("Items", loop)]);
        var workflow = NativeExecutableMapper.Map(
            WithIncidentStrategy(Executable(Sequence("root", items), StoredVariable(driver, "card", "Card", alias: "String")),
                IncidentStrategyBuiltIns.ContinueWithIncidentsReference),
            KernelHostCapabilities.All with { HasStorageDriver = key => key == RememberingStorageDriver.Key },
            definition: null, activityRegistry: services.GetRequiredService<IActivityRegistry>());
        var condition = new RepairableCondition();
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            Expressions = condition,
            RepeatableRegisteredInputs = true,
            ValueStorage = new HostValueStorage(new RuntimeDurableValueStorageDriverRegistry([new RememberingStorageDriver()])),
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>()),
            RunRegisteredLeaf = (_, _) => ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Complete, Canary, "Done"))
        });

        var run = await FinishBurstAsync(await NativeTurn.StartAsync(model, workflow, mode: Native.Modes.Durable));
        Assert.Equal(Native.NativeLabels.Yes, run.Labels[Native.NativeLabels.AwaitsRetry]);
        run = await RetryAsync("still-broken");
        Assert.Equal(Native.NativeLabels.Yes, run.Labels[Native.NativeLabels.AwaitsRetry]);
        condition.Repaired = true;
        run = await RetryAsync("repaired");

        Assert.Equal(Contract.ActorStatus.Finished, run.Status);
        Assert.Null(run.Labels[Native.NativeLabels.AwaitsRetry]);

        async Task<NativeTurn> RetryAsync(string operation)
        {
            var waiting = Assert.Single(run.Native.Frames.Values, frame => frame.Intervention is not null);
            return await FinishBurstAsync(await run.DeliverAsync(model, new Contract.Message(operation, Native.NativeRetry.Kind, JsonSerializer.Serialize(
                new Native.NativeRetry(operation, waiting.Id, waiting.Intervention!.Id, "operator repaired the condition")))));
        }

        async Task<NativeTurn> FinishBurstAsync(NativeTurn turn)
        {
            AssertSavesNoResult(turn);
            while (turn.Status == Contract.ActorStatus.Running && turn.Sent.Any(sent => sent.Message.Kind == Native.NativeKinds.Continue))
                AssertSavesNoResult(turn = await turn.ResumeAsync(model));
            return turn;
        }

        static void AssertSavesNoResult(NativeTurn turn) =>
            Assert.DoesNotContain(Canary, JsonSerializer.Serialize(turn.Native), StringComparison.Ordinal);
    }

    private sealed class RepairableCondition : Native.INativeExpressions, Native.INativeExpressionSession
    {
        public bool Repaired { get; set; }

        public Native.INativeExpressionSession Open(CancellationToken cancellationToken) => this;

        // A repaired condition ends the loop.
        public JsonNode? Evaluate(Native.HostExpression expression, IReadOnlyDictionary<string, JsonNode?> parameters, IReadOnlyDictionary<string, JsonNode?> variables) =>
            Repaired ? false : throw new Native.NativeExpressionException("Input unavailable.");

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
