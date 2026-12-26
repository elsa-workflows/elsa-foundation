using Elsa.Workflows.Engine.Serving;
using System.Reflection;
using System.Text.Json;
using Elsa.Activities;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Persistence.Core.Extensions;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed partial class EngineStandalonePreparedStartTests
{
    private const string Singleton = "singleton";
    private const string Other = "other";

    [Fact]
    public Task Sqlite_a_trigger_does_not_start_a_singleton_that_runs() => CheckSingletonAsync(false);

    [Trait("Database", "Server")]
    [SkippableFact]
    public Task PostgreSql_a_trigger_does_not_start_a_singleton_that_runs()
    {
        ServerTestDatabase.RequireServer();
        return CheckSingletonAsync(true);
    }

    private static async Task CheckSingletonAsync(bool postgres)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        await using var stores = await EngineTestStores.CreateAsync(postgres, token);
        var clock = new TestClock(DateTimeOffset.UtcNow);
        var lostRefusal = new LoseFirstRefusal();
        await using var host = OpenActivationHost(stores, clock, lostRefusal: lostRefusal);
        await EnablePreparedRuntimeSchemaAsync(host, token);
        await using var operation = await host.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Persistence);
        var services = operation.ServiceProvider;
        await PublishAsync(services, WithActivationStrategy(Waiting(Singleton), "Singleton"), 0, clock.GetUtcNow(), token);
        await PublishAsync(services, Waiting(Other), 0, clock.GetUtcNow(), token);
        await WriteTriggerAsync(services, EventId, "event", new { name = EventId }, [Singleton, Other], clock.GetUtcNow(), token);
        var shell = host.Services.GetRequiredService<EngineShellRuntime>();
        await shell.StartAsync(token);
        try
        {
            await host.StartAsync(token);
            var first = await ReadAsync(await SendAsync("first"));
            var run = Assert.IsType<RuntimeTargetAcceptanceReceipt>(ProgressOf(first, Singleton).Receipt).ActorReference;

            // The host loses the first refusal before it is saved, so a retry asks the engine again.
            var second = await SendAsync("second");
            Assert.True(lostRefusal.Lost);
            var unsettled = await ReadAsync(second);
            var owed = ProgressOf(unsettled, Singleton);
            Assert.Equal(RuntimeRecipientPhase.DispatchCommitted, owed.Phase);
            var retry = await services.GetRequiredService<IRuntimeIngressDeliveryStore>().ControlAsync(new(DeliveryScope, second,
                unsettled.SourceFingerprint, unsettled.SubscriptionDelivery.SelectionFingerprint, EventId, "reader", "retry", "retry",
                RuntimeIngressControlKind.RetryRecipients, [new(owed.RecipientId, RuntimeIngressInspection.ProgressFingerprint(owed))])
            {
                ExpectedTriggerRevision = unsettled.StandaloneIngress.TriggerRevision
            }, token);
            Assert.Equal(RuntimeIngressControlOutcome.RetryScheduled, Assert.Single(retry.Receipt.Recipients).Outcome);
            await ProcessAsync(services, token);

            var refused = await ReadAsync(second);
            Assert.Equal(RuntimeRecipientPhase.TargetRefused, ProgressOf(refused, Singleton).Phase);
            Assert.Equal(RuntimeRecipientPhase.TargetAccepted, ProgressOf(refused, Other).Phase);
            Assert.Equal(RuntimePostCommitOutboxStatus.Delivered, refused.Status);
            Assert.Equal(["Refused", "Started"], await ReadDispatchesAsync(second));

            var runs = services.GetRequiredService<EngineRuns>();
            while (!await runs.IsWaitingAsync(new(run), token)) await Task.Delay(20, token);
            await services.GetRequiredService<IWorkflowEvents>().PublishAsync("event:" + FinishEvent, null, new("finish"), token);
            while ((await runs.GetAsync(new(run), token)).Run?.View.Header.EndedAt is null) await Task.Delay(20, token);

            // The refused request stays refused, and a new one starts.
            clock.Advance(TimeSpan.FromMinutes(2));
            Assert.Equal(new RuntimePostCommitOutboxProcessResult(0, 0, 0), await ProcessAsync(services, token));
            Assert.Equal(RuntimeRecipientPhase.TargetAccepted, ProgressOf(await ReadAsync(await SendAsync("third")), Singleton).Phase);
        }
        finally { await StopAsync(shell); }

        static WorkflowExecutable Waiting(string definition)
        {
            var model = ExecutableOf(definition, definition, Wait("wait", FinishEvent));
            return new(model.Identity, model.RootActivity, model.CreatedAt, model.CompatibilityMetadata, model.IncidentStrategy,
                new(WorkflowExecutableInputContract.CurrentVersion, []), model.Dependencies);
        }

        static RuntimeRecipientProgress ProgressOf(RuntimePostCommitOutboxItem item, string definition)
        {
            var recipient = item.SubscriptionDelivery.Recipients.Single(recipient => recipient.LogicalDefinitionId == definition);
            return item.SubscriptionDelivery.Progress.Single(progress => progress.RecipientId == recipient.RecipientId);
        }

        async Task<string> SendAsync(string sourceKey)
        {
            var empty = JsonSerializer.SerializeToElement(new { });
            var accepted = await services.GetRequiredService<IStandaloneTriggerIngress<FixtureEvent>>()
                .AdmitAsync(new(EventId, sourceKey, EventSchema, empty, empty), token);
            await ProcessAsync(services, token);
            return accepted.AdmissionId;
        }

        async Task<RuntimePostCommitOutboxItem> ReadAsync(string delivery) => Assert.IsType<RuntimePostCommitOutboxItem>(
            await services.GetRequiredService<IRuntimeIngressDeliveryStore>().FindDeliveryAsync(DeliveryScope, delivery, token));

        async Task<string[]> ReadDispatchesAsync(string delivery)
        {
            using var client = new HttpClient { BaseAddress = new Uri(host.Urls.Single()) };
            using var view = JsonDocument.Parse(await client.GetStringAsync("/runtime/standalone-trigger-deliveries/" + Uri.EscapeDataString(delivery), token));
            return view.RootElement.GetProperty("recipients").EnumerateArray()
                .Select(recipient => recipient.GetProperty("dispatch").GetString()!).Order().ToArray();
        }
    }

    private interface IPreparedStartStore : IRuntimeIngressDeliveryStore, IRuntimePreparedStartHandoff;

    /// <summary>Fails the first attempt to save a refusal.</summary>
    private sealed class LoseFirstRefusal
    {
        internal bool Lost { get; private set; }

        internal IRuntimeIngressDeliveryStore Wrap(IRuntimeIngressDeliveryStore physical)
        {
            var store = DispatchProxy.Create<IPreparedStartStore, Store>();
            ((Store)store).Bind(this, physical);
            return store;
        }

        private class Store : DispatchProxy
        {
            private LoseFirstRefusal? _owner;
            private IRuntimeIngressDeliveryStore? _physical;

            internal void Bind(LoseFirstRefusal owner, IRuntimeIngressDeliveryStore physical) => (_owner, _physical) = (owner, physical);

            protected override object? Invoke(MethodInfo? method, object?[]? arguments)
            {
                if (method!.Name != nameof(IRuntimePreparedStartHandoff.RefusePreparedStartAsync) || _owner!.Lost)
                    return method.Invoke(_physical, BindingFlags.DoNotWrapExceptions, binder: null, arguments, culture: null);
                _owner.Lost = true;
                return ValueTask.FromException<RuntimePostCommitOutboxItem>(new IOException("The refusal was lost."));
            }
        }
    }
}
