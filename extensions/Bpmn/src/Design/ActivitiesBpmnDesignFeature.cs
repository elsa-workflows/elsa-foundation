using CShells.Features;
using Elsa.Activities.Bpmn.Internal;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Activities.Bpmn.Design;

/// <summary>Authored BPMN structures and their lowering, without an interpreter dependency.</summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Activities")]
[ManifestFeatureCategory("Design")]
[ShellFeature(name: "ActivitiesBpmnDesign", DisplayName = "Activities BPMN (Design)",
    Description = "BPMN authored structures and executable lowering.")]
public class ActivitiesBpmnDesignFeature : IShellFeature
{
    public virtual void ConfigureServices(IServiceCollection services)
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IActivityStructureHandler, BpmnStructureHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IActivityStructureHandler, BpmnDocumentStructureHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IActivityStructureHandler, BpmnDocumentScopeViewHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDraftValidator, BpmnScopeViewSourceValidator>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDraftValidator, BpmnDocumentAdmissionValidator>());
    }
}
