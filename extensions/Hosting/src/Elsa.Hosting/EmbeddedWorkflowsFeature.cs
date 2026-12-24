using System.ComponentModel;
using CShells.Features;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Activities.Design.Reconciliation.Clr;
using Elsa.Tasks.Core;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Hosting;

/// <summary>
/// Publishes the workflows the app added. Publishing normally reads activities from the authoring database; here they are the
/// installed classes, so an embedded app needs no authoring tables.
/// <see cref="ElsaServiceCollectionExtensions.AddElsa"/> enables this feature. It is public because CShells finds only public features.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
[ShellFeature(name: "ElsaEmbeddedWorkflows", DependsOn = new object[] { "WorkflowsPublishing", "ClrActivityReconciliation", "Tasks" })]
public sealed class EmbeddedWorkflowsFeature : IShellFeature
{
    internal EmbeddedWorkflows Workflows { get; set; } = new();

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton(Workflows);
        Workflows.AddActivitiesTo(services);
        services.AddScoped<InstalledActivities>();
        services.AddScoped<IActivityDefinitionVersionStore>(provider => provider.GetRequiredService<InstalledActivities>());
        services.AddScoped<IActivityDefinitionLookup>(provider => provider.GetRequiredService<InstalledActivities>());
        services.AddSingleton<IActivityDefinitionVersionPublicationStore, NoReusableActivities>();
        services.AddSingleton<IWorkflowDefinitionStore, NoStoredWorkflows>();
        services.AddSingleton<IWorkflowDefinitionVersionStore, NoStoredWorkflowVersions>();
        services.AddScoped<IStartupTask, PublishWorkflows>();
    }
}
