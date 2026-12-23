using BulkDispatch = Elsa.Activities.DispatchWorkflow.Runtime.Activities.BulkDispatchWorkflows;
using CShells.Features;
using Elsa.Activities.Runtime.Core.Models;
using Dispatch = Elsa.Activities.DispatchWorkflow.Runtime.Activities.DispatchWorkflow;
using Elsa.Activities.DispatchWorkflow.Design.Services;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Activities.DispatchWorkflow.Design;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Activities")]
[ManifestFeatureCategory("Design")]
[ShellFeature(
    name: "ActivitiesDispatchWorkflowDesign",
    DisplayName = "Activities Dispatch Workflow (Design)",
    Description = "Provides live Published workflow options and exact publication pins for DispatchWorkflow, the warning for a target given by an expression, and the BulkDispatchWorkflows slots and Dispatch slot check.",
    DependsOn = new object[] { "WorkflowsDesignApi", "WorkflowsPublishing" })]
public class DispatchWorkflowDesignFeature : IShellFeature
{
    public virtual void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton(new RuntimeActivityRegistration(typeof(Dispatch),
            Availability: capabilities => capabilities is { Children: false }
                ? "Dispatch Workflow is unavailable on this host. Start the other workflow from an event or an HTTP endpoint."
                : null)
        {
            PersistedFrameType = "Kernel.Native.DispatchWorkflow",
            ReadsVersionZeroWaitState = true,
            PreserveAbsentCaptures = ["output"],
            LegacyWorkflowReferenceMetadata = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["WorkflowDefinitionId"] = Elsa.Activities.DispatchWorkflow.Runtime.Constants.DispatchWorkflowConstants.PinnedTargetMetadataKey
            }
        });
        services.AddKeyedSingleton<ObjectFactory<IStatefulActivity>>(typeof(Dispatch), static (_, _) =>
            static (_, _) => Dispatch.ForKernel());
        services.AddSingleton(new RuntimeActivityRegistration(typeof(BulkDispatch)));
        BulkDispatch.ConfigureRecoveryPosition(services);

        services.TryAddEnumerable(ServiceDescriptor.Scoped<IActivityInputOptionsProvider, WorkflowDefinitionOptionsProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IExecutableCompilationSource, DispatchPinSource>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IActivityStructureHandler, BulkDispatchWorkflowsStructureHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStructuralStartEntryProvider, BulkDispatchWorkflowsStructureHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDraftValidator, BulkDispatchSlotValidator>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDraftValidator, DispatchComputedTargetValidator>());
    }
}
