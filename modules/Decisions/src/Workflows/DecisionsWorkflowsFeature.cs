using CShells.Features;
using Elsa.Activities;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Decisions.Workflows;

/// <summary>Registers decision authoring, immutable workflow pins, execution and controlled disclosure for the workflow engine.</summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestExtension("capabilityGroupId", "elsa.decisions")]
[ManifestFeatureCategory("Decisions")]
[ManifestFeatureCategory("Workflows")]
[ShellFeature(name: "DecisionsWorkflows", DisplayName = "Decision Workflows",
    Description = "Evaluates exact published decisions in workflows.",
    DependsOn = new object[] { "DecisionsApi", "ActivitiesRuntimeHosting",
        "WorkflowsRuntimeHosting", "WorkflowsRuntimeApi", "WorkflowsPublishingApi" })]
public sealed class DecisionsWorkflowsFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddActivity<EvaluateDecision>(options =>
        {
            options.BeforeExecution = DecisionPreExecution.Registration;
            options.UsesInvocationIdentity = true;
        });

        services.AddHttpContextAccessor();
        services.TryAddScoped<DecisionRunner>();
        services.TryAddScoped<IDecisionPublicationAuthorizer, DecisionPublicationAuthorizer>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IExecutableCompilationSource, DecisionPinSource>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IActivityInputSourceConstraintProvider, DecisionInputSourceConstraintProvider>());
        services.TryAddScoped<DecisionWorkflowResources>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IPermissionResourceHandler, DecisionWorkflowResourceHandler>());
    }
}
