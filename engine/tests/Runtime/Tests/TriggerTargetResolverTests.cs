using System.Text.Json;
using Elsa.Events;
using Elsa.Events.Core.Contracts;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Services.Executables;
using Elsa.Workflows.Runtime.Services.Triggers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed class TriggerTargetResolverTests
{
    private const string Definition = "orders";
    private const string Slot = "default";
    private static readonly PersistenceScope Scope = new("tenant");

    /// <summary>A standalone trigger hands its start over in the database, which an Ephemeral run cannot take over (ADR 0099).</summary>
    [Theory]
    [InlineData(PersistenceMode.Ephemeral, PersistenceMode.Balanced, "target-persistence-mode-unsupported")]
    [InlineData(null, PersistenceMode.Ephemeral, "target-persistence-mode-unsupported")]
    [InlineData(PersistenceMode.Durable, PersistenceMode.Ephemeral, null)]
    public async Task An_Ephemeral_workflow_is_no_target(PersistenceMode? chosen, PersistenceMode hostDefault, string? finding) =>
        AssertFinding(finding, await ResolveAsync(Executable(chosen), hostDefault));

    [Theory]
    [InlineData(true, "target-activation-strategy-unsupported")]
    [InlineData(false, null)]
    public async Task A_workflow_whose_strategy_needs_a_correlation_id_is_no_target(bool requiresCorrelationId, string? finding) =>
        AssertFinding(finding, await ResolveAsync(Executable(null, "Test"), PersistenceMode.Balanced, new Strategy(requiresCorrelationId)));

    [Fact]
    public async Task A_workflow_whose_strategy_the_host_lacks_is_no_target() =>
        AssertFinding("target-activation-strategy-unsupported", await ResolveAsync(Executable(null, "Test"), PersistenceMode.Balanced));

    private static void AssertFinding(string? finding, ResolvedTriggerTarget target)
    {
        Assert.Equal(finding is null, target.Available);
        Assert.Equal(finding, target.Findings.SingleOrDefault()?.Code);
    }

    private static async Task<ResolvedTriggerTarget> ResolveAsync(WorkflowExecutable executable, PersistenceMode hostDefault,
        params IWorkflowActivationStrategy[] strategies)
    {
        var services = new ServiceCollection();
        new EventsFeature().ConfigureServices(services);
        services.AddSingleton<ITriggerTargetModelSource, NativeTriggerTargetModelSource>();
        services.AddScoped<IEventHandler<TriggerTargetModelsDiscovering>, CollectTriggerTargetModels>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var now = DateTimeOffset.UtcNow;
        var executables = new InMemoryWorkflowExecutableStore();
        var sources = new InMemoryWorkflowExecutableSourceReferenceStore(executables, TimeProvider.System);
        var slots = new InMemoryWorkflowActivationAuthority();
        await executables.SaveAsync(executable);
        await slots.TryActivateAsync(new(Definition, Slot, "activation", WorkflowActivationSource.Publishing, 0, now));
        var slot = (await slots.FindAsync(Definition, Slot))!;
        await sources.SaveAsync(new(WorkflowActivationReferenceIdentity.Create("activation"), "artifact", "definition", Definition, "1", Definition,
            "version", "1", now, now, WorkflowExecutableReferenceScope.Published, TenantId: Scope.Value, ActivationId: "activation", SlotId: slot.SlotId));

        return await new TriggerTargetResolver(slots, sources, executables, new Access(), TimeProvider.System, strategies,
                scope.ServiceProvider.GetRequiredService<IInlineEventPublisher>(), new Modes(hostDefault))
            .ResolveAsync(new(Scope, Scope.Value), Definition, Slot, CancellationToken.None);
    }

    private static WorkflowExecutable Executable(PersistenceMode? mode, string? strategy = null) => new(
        new("artifact", Definition, "version", "1", "sha256:artifact"),
        new("node", "node", "test/activity", "1.0.0", "test", JsonSerializer.SerializeToElement(new { }),
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>()),
        DateTimeOffset.UnixEpoch, new Dictionary<string, string>(),
        IncidentStrategyBuiltIns.FaultReference, new(WorkflowExecutableInputContract.CurrentVersion, []), [], [], [], mode,
        workflowVariables: null, valuePolicies: null, activationStrategy: strategy);

    private sealed class Strategy(bool requiresCorrelationId) : IWorkflowActivationStrategy
    {
        public string Alias => "Test";
        public string DisplayName => "Test";
        public string Description => "Test";
        public bool RequiresCorrelationId => requiresCorrelationId;
        public string GetExclusiveKey(WorkflowActivationContext context) => context.DefinitionId;
    }

    private sealed class Modes(PersistenceMode hostDefault) : IRuntimePersistenceModeResolver
    {
        public PersistenceMode Default => hostDefault;

        public PersistenceMode Resolve(WorkflowExecutable executable) => executable.PersistenceMode ?? hostDefault;
    }

    private sealed class Access : IPersistenceAccessContextAccessor
    {
        public PersistenceAccessContext Current => PersistenceAccessContext.Scoped(Scope);
    }
}
