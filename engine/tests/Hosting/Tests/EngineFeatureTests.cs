using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Hosting;
using Elsa.Workflows.Runtime.Services.Executables;
using Elsa.Workflows.Runtime.Services.Triggers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>The engine's shell feature: what it replaces in a shell, what it leaves out, and what it requires of the host.</summary>
public sealed class EngineFeatureTests
{
    private sealed class LibraryObserver : IWorkflowTriggerIndexObserver
    {
        public ValueTask OnTriggersIndexedAsync(WorkflowTriggerIndexSnapshot snapshot, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }

    /// <summary>A shell's own coordinator, which the feature must not replace without a word.</summary>
    private sealed class CustomCoordinator : IWorkflowActivationCoordinator
    {
        public ValueTask<WorkflowActivationResult> ActivateAsync(WorkflowActivationCommand command, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<WorkflowActivationResult> DeactivateAsync(WorkflowDeactivationCommand command, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<WorkflowActivationResult> ActivateMaterialAsync(WorkflowMaterialActivationCommand command, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<WorkflowActivationResult> DeactivateMaterialAsync(WorkflowMaterialDeactivationCommand command, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<WorkflowActivationResult> EnsureServingAsync(string workflowDefinitionId, string slotName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>Publication defaults with optional host-owned engine serving.</summary>
    private static ServiceCollection Shell(bool hostComposesEngine = true)
    {
        var services = new ServiceCollection();
        WorkflowPublicationDefaults.Add(services);
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IWorkflowTriggerIndexObserver, LibraryObserver>());
        if (hostComposesEngine)
        {
            services.AddSingleton(new EngineServing());
            services.AddSingleton<IScheduleActors>(new UnavailableScheduleActors("no schedules here"));
        }
        return services;
    }

    [Fact]
    public async Task The_feature_replaces_the_coordinator_and_the_extractor_and_keeps_publication_observers()
    {
        var services = Shell();
        var feature = new WorkflowsEngineFeature();
        feature.ConfigureServices(services);

        feature.PostConfigureServices(services);

        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IWorkflowActivationCoordinator));
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IWorkflowTriggerBindingExtractor));
        Assert.Contains(services, descriptor => descriptor.ImplementationType == typeof(LibraryObserver));
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();
        Assert.IsType<EngineActivationCoordinator>(scope.ServiceProvider.GetRequiredService<IWorkflowActivationCoordinator>());
        Assert.IsType<EngineTriggerBindingExtractor>(scope.ServiceProvider.GetRequiredService<IWorkflowTriggerBindingExtractor>());
        Assert.IsType<LibraryObserver>(Assert.Single(scope.ServiceProvider.GetServices<IWorkflowTriggerIndexObserver>()));
    }

    [Fact]
    public void Without_engine_the_shell_keeps_default_publication_services()
    {
        var services = Shell();

        Assert.Contains(services, descriptor => descriptor.ImplementationType == typeof(WorkflowActivationCoordinator));
        Assert.Contains(services, descriptor => descriptor.ImplementationType == typeof(WorkflowTriggerBindingExtractor));
    }

    [Fact]
    public void A_shell_on_a_host_that_composes_no_engine_is_refused()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => new WorkflowsEngineFeature().PostConfigureServices(Shell(hostComposesEngine: false)));

        Assert.Contains("EngineServing", refused.Message, StringComparison.Ordinal);
        Assert.Contains("WorkflowsRuntimeHosting", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_shell_with_its_own_coordinator_is_refused_with_it_named()
    {
        var services = Shell();
        services.RemoveAll<IWorkflowActivationCoordinator>();
        services.AddScoped<IWorkflowActivationCoordinator, CustomCoordinator>();

        var refused = Assert.Throws<InvalidOperationException>(() => new WorkflowsEngineFeature().PostConfigureServices(services));

        Assert.Contains(typeof(CustomCoordinator).FullName!, refused.Message, StringComparison.Ordinal);
        Assert.Contains(WorkflowsEngineFeature.FeatureName, refused.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(IWorkflowActivationCoordinator), refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_shell_with_a_coordinator_from_a_factory_is_refused()
    {
        var services = Shell();
        services.AddScoped<IWorkflowActivationCoordinator>(_ => new CustomCoordinator());

        var refused = Assert.Throws<InvalidOperationException>(() => new WorkflowsEngineFeature().PostConfigureServices(services));

        Assert.Contains("a factory", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_shell_with_its_own_extractor_is_refused_with_it_named()
    {
        var services = Shell();
        services.RemoveAll<IWorkflowTriggerBindingExtractor>();
        services.AddSingleton<IWorkflowTriggerBindingExtractor>(new EngineTriggerBindingExtractor());

        var refused = Assert.Throws<InvalidOperationException>(() => new WorkflowsEngineFeature().PostConfigureServices(services));

        Assert.Contains(typeof(EngineTriggerBindingExtractor).FullName!, refused.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(IWorkflowTriggerBindingExtractor), refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_feature_is_found_in_the_shell_that_composes_it()
    {
        var engine = Shell();
        new WorkflowsEngineFeature().PostConfigureServices(engine);
        await using var engineShell = engine.BuildServiceProvider();
        await using var oldCore = Shell().BuildServiceProvider();

        Assert.True(WorkflowsEngineFeature.IsComposedIn(engineShell));
        Assert.False(WorkflowsEngineFeature.IsComposedIn(oldCore));
    }

    [Fact]
    public void The_old_core_types_are_named_by_their_types()
    {
        Assert.Equal(WorkflowsEngineFeature.DefaultCoordinatorTypeName, typeof(WorkflowActivationCoordinator).FullName);
        Assert.Equal(WorkflowsEngineFeature.DefaultExtractorTypeName, typeof(WorkflowTriggerBindingExtractor).FullName);
    }
}
