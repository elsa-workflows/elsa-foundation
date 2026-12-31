using CShells.Features;
using Elsa.Agent.JsonSchema;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Publishing.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Agent.Design;

/// <summary>Contributes agents to the ordinary versioned activity publication pipeline.</summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Agent")]
[ManifestFeatureCategory("Design")]
[ShellFeature(name: "AgentDesign", DisplayName = "Agents (Design)",
    Description = "Publishes agents as native versioned activities.",
    DependsOn = new object[] { "ActivitiesDesignApi", "WorkflowsPublishing" })]
public class AgentDesignFeature : IShellFeature
{
    /// <inheritdoc />
    public virtual void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddScoped<AgentSchemaValidator>();
        services.AddScoped<AgentSchemaCompiler>();
        services.AddScoped<AgentPublicationPreparer>();
        services.AddScoped<AgentCompatibility>();
        services.AddScoped<IActivityProvider, AgentActivityProvider>();
        services.AddScoped<IActivityTemplateProviderCompiler, AgentTemplateCompiler>();
        services.AddScoped<IActivityTemplateDependencyDiscoverer, AgentDependencyDiscoverer>();
    }
}
