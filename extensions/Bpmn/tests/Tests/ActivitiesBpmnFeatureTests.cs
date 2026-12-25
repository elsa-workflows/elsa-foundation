using Elsa.Activities.Bpmn.Core;
using Elsa.Activities.Bpmn.Design;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Design.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Activities.Bpmn.Tests;

public sealed class ActivitiesBpmnFeatureTests
{
    [Fact]
    public void The_activities_are_registered_for_authoring_and_refused_at_publication()
    {
        var services = new ServiceCollection();
        new ActivitiesBpmnFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var registrations = scope.ServiceProvider.GetRequiredService<IActivityRegistry>().All;
        Assert.Equal([BpmnActivityIdentities.DecisionType, BpmnActivityIdentities.ProcessType],
            registrations.Select(registration => registration.Descriptor.Type).Order(StringComparer.Ordinal));
        Assert.All(registrations, registration => Assert.StartsWith("This host cannot execute BPMN activities", registration.Unavailable));
        // The trimmed outcome becomes both the result and the completion outcome, so it cannot hold a secret.
        var decision = registrations.Single(registration => registration.Descriptor.Type == BpmnActivityIdentities.DecisionType);
        Assert.Equal(SecretBindingRefusalReason.EchoedToOutput, Assert.Single(decision.Descriptor.Inputs).SecretBindingRefusal);
    }

    [Fact]
    public void Design_registration_provides_authoring_and_is_repeatable()
    {
        var services = new ServiceCollection();
        var feature = new ActivitiesBpmnDesignFeature();
        feature.ConfigureServices(services);
        feature.ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        var handlers = provider.GetServices<IActivityStructureHandler>().ToArray();
        Assert.Equal(3, handlers.Length);
        Assert.All(handlers, item => Assert.True(item.SupportsScopedVariables));
        var handler = Assert.Single(handlers, item => item.Kind == BpmnActivityIdentities.StructureKind &&
            item.SchemaVersion == BpmnActivityIdentities.StructureSchemaVersion);
        Assert.Equal(typeof(Models.BpmnAuthoredStructure), handler.AuthoredPayloadType);
        Assert.Equal(typeof(Models.BpmnAuthoredDocument), Assert.Single(handlers, item =>
            item.Kind == BpmnActivityIdentities.StructureKind && item.SchemaVersion == Models.BpmnAuthoredDocument.SchemaVersion).AuthoredPayloadType);
        Assert.Null(Assert.Single(handlers, item => item.Kind == Models.BpmnDocumentScopeView.Kind &&
            item.SchemaVersion == Models.BpmnDocumentScopeView.SchemaVersion).AuthoredPayloadType);
        var validators = services.Where(item => item.ServiceType == typeof(Elsa.Workflows.Design.Validations.Core.Contracts.IDraftValidator)).ToArray();
        Assert.Equal(2, validators.Length);
        Assert.All(validators, item => Assert.Equal(ServiceLifetime.Scoped, item.Lifetime));
        Assert.DoesNotContain(typeof(ActivitiesBpmnDesignFeature).Assembly.GetReferencedAssemblies(),
            assembly => assembly.Name is "Elsa.Activities.Bpmn" or "Bpmn.Model" or "Bpmn.Semantics");
    }
}
