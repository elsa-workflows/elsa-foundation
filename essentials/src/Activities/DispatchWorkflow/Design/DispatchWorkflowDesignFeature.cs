using CShells.Features;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.DispatchWorkflow.Design.Services;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Activities.DispatchWorkflow.Design;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Activities")]
[ManifestFeatureCategory("Design")]
[ShellFeature(
    name: "ActivitiesDispatchWorkflowDesign",
    DisplayName = "Activities Dispatch Workflow (Design)",
    Description = "Provides live Published workflow options and exact publication pins for DispatchWorkflow.",
    DependsOn = new object[] { "WorkflowsDesignApi", "WorkflowsPublishing" })]
public class DispatchWorkflowDesignFeature : IShellFeature
{
    public virtual void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton(new RuntimeActivityRegistration(typeof(Elsa.Activities.DispatchWorkflow.Runtime.Activities.DispatchWorkflow),
            UseNativeTwin: true, Availability: capabilities => capabilities is { Children: false }
                ? "Dispatch Workflow is unavailable on this host. Start the other workflow from an event or an HTTP endpoint."
                : null));

        services.TryAddEnumerable(ServiceDescriptor.Scoped<IActivityInputOptionsProvider, WorkflowDefinitionOptionsProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IExecutableCompilationSource, DispatchPinSource>());
    }
}
