using System.Text.Json;
using CShells.Features;
using Elsa.Activities.DispatchWorkflow.Design.Services;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using BulkDispatch = Elsa.Activities.DispatchWorkflow.Runtime.Activities.BulkDispatchWorkflows;
using Dispatch = Elsa.Activities.DispatchWorkflow.Runtime.Activities.DispatchWorkflow;

namespace Elsa.Activities.DispatchWorkflow.Design;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Activities")]
[ManifestFeatureCategory("Design")]
[ShellFeature(
    name: "ActivitiesDispatchWorkflowDesign",
    DisplayName = "Activities Dispatch Workflow (Design)",
    Description = "Registers DispatchWorkflow and BulkDispatchWorkflows, with the published workflow options, the check of literal child inputs, the warning for a target given by an expression, and the slots of BulkDispatchWorkflows.",
    DependsOn = new object[] { "WorkflowsDesignApi", "WorkflowsPublishing" })]
public class DispatchWorkflowDesignFeature : IShellFeature
{
    public virtual void ConfigureServices(IServiceCollection services)
    {
        services.AddActivity<Dispatch>(options =>
        {
            // Without waiting there is no child output to store.
            options.KeepsVariablesWithout("output");
            options.UnavailableWithout(capabilities => capabilities.Children,
                "Dispatch Workflow is unavailable on this host. Start the other workflow from an event or an HTTP endpoint.");
        });
        services.AddActivity<BulkDispatch>();
        services.AddKeyedSingleton<Func<int, JsonElement, ChildActivation, long?>>(typeof(BulkDispatch), BulkDispatch.RecoveryPosition);

        services.TryAddEnumerable(ServiceDescriptor.Scoped<IActivityInputOptionsProvider, WorkflowDefinitionOptionsProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IExecutableCompilationSource, DispatchInputsCheck>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IActivityStructureHandler, BulkDispatchWorkflowsStructureHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStructuralStartEntryProvider, BulkDispatchWorkflowsStructureHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDraftValidator, BulkDispatchSlotValidator>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDraftValidator, DispatchComputedTargetValidator>());
    }
}
