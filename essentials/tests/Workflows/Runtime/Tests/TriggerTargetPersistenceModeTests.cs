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

/// <summary>A standalone trigger hands its start over in the database, which an Ephemeral run cannot take over (ADR 0099).</summary>
public sealed class TriggerTargetPersistenceModeTests
{
    private const string Definition = "orders";
    private const string Slot = "default";
    private static readonly PersistenceScope Scope = new("tenant");

    [Theory]
    [InlineData(PersistenceMode.Ephemeral, PersistenceMode.Balanced, "target-persistence-mode-unsupported")]
    [InlineData(null, PersistenceMode.Ephemeral, "target-persistence-mode-unsupported")]
    [InlineData(PersistenceMode.Durable, PersistenceMode.Ephemeral, null)]
    public async Task An_Ephemeral_workflow_is_no_target(PersistenceMode? chosen, PersistenceMode hostDefault, string? finding)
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
        await executables.SaveAsync(Executable(chosen));
        await slots.TryActivateAsync(new(Definition, Slot, "activation", WorkflowActivationSource.Publishing, 0, now));
        var slot = (await slots.FindAsync(Definition, Slot))!;
        await sources.SaveAsync(new(WorkflowActivationReferenceIdentity.Create("activation"), "artifact", "definition", Definition, "1", Definition,
            "version", "1", now, now, WorkflowExecutableReferenceScope.Published, TenantId: Scope.Value, ActivationId: "activation", SlotId: slot.SlotId));

        var target = await new TriggerTargetResolver(slots, sources, executables, new Access(), TimeProvider.System,
                scope.ServiceProvider.GetRequiredService<IInlineEventPublisher>(), new Modes(hostDefault))
            .ResolveAsync(new(Scope, Scope.Value), Definition, Slot, CancellationToken.None);

        Assert.Equal(finding is null, target.Available);
        Assert.Equal(finding, target.Findings.SingleOrDefault()?.Code);
    }

    private static WorkflowExecutable Executable(PersistenceMode? mode) => new(
        new("artifact", Definition, "version", "1", "sha256:artifact"),
        new("node", "node", "test/activity", "1.0.0", "test", JsonSerializer.SerializeToElement(new { }),
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>()),
        new Dictionary<string, WorkflowExecutableResumeTarget>(), DateTimeOffset.UnixEpoch, new Dictionary<string, string>(),
        new(WorkflowExecutableInputContract.CurrentVersion, []), [], [], [], IncidentStrategyBuiltIns.FaultReference, mode);

    private sealed class Modes(PersistenceMode hostDefault) : IRuntimePersistenceModeResolver
    {
        public PersistenceMode Resolve(WorkflowExecutable executable) => executable.PersistenceMode ?? hostDefault;
    }

    private sealed class Access : IPersistenceAccessContextAccessor
    {
        public PersistenceAccessContext Current => PersistenceAccessContext.Scoped(Scope);
    }
}
