using Elsa.Activities.DispatchWorkflow.Design;
using Elsa.Activities.DispatchWorkflow.Design.Services;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Activities.DispatchWorkflow.Tests;

public sealed class DispatchWorkflowDesignFeatureTests
{
    // Kept beside the composition test: idempotence, registering twice adds each source once.
    [Fact]
    public void ConfigureServices_registers_options_and_compilation_sources_once()
    {
        var services = new ServiceCollection();
        var feature = new DispatchWorkflowDesignFeature();

        feature.ConfigureServices(services);
        feature.ConfigureServices(services);

        var optionsProvider = Assert.Single(
            services,
            descriptor => descriptor.ServiceType == typeof(IActivityInputOptionsProvider) &&
                          descriptor.ImplementationType == typeof(WorkflowDefinitionOptionsProvider));
        Assert.Equal(ServiceLifetime.Scoped, optionsProvider.Lifetime);

        var compilationSource = Assert.Single(
            services,
            descriptor => descriptor.ServiceType == typeof(IExecutableCompilationSource) &&
                          descriptor.ImplementationType == typeof(DispatchPinSource));
        Assert.Equal(ServiceLifetime.Scoped, compilationSource.Lifetime);

        // Spec 1255 FR-017: the validator that warns about a target given by an expression.
        var computedTargetValidator = Assert.Single(
            services,
            descriptor => descriptor.ServiceType == typeof(Elsa.Workflows.Design.Validations.Core.Contracts.IDraftValidator) &&
                          descriptor.ImplementationType == typeof(DispatchComputedTargetValidator));
        Assert.Equal(ServiceLifetime.Scoped, computedTargetValidator.Lifetime);

        Assert.DoesNotContain(
            services,
            descriptor => descriptor.ServiceType == typeof(IExecutableNodeMetadataSource) &&
                          descriptor.ImplementationType == typeof(DispatchPinSource));
    }
}
