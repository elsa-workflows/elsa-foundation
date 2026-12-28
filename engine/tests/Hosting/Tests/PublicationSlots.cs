using Elsa.Locking.Core;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa.Workflows.Publishing.Api;
using Elsa.Workflows.Publishing.Api.Handlers;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>Publishing's own way to take a workflow out of service and back, over the parts a test composed itself.</summary>
internal static class PublicationSlots
{
    public static IPublicationSlotUnpublisher Unpublisher(IWorkflowActivationAuthority authority, IWorkflowActivationCoordinator coordinator,
        IPublicationRecordStore records, IWorkflowExecutableStore executables, IWorkflowExecutableSourceReferenceStore references, IDistributedLockProvider locks, TimeProvider clock) =>
        Resolve<IPublicationSlotUnpublisher>(services => services.AddSingleton(authority).AddSingleton(coordinator).AddSingleton(records)
            .AddSingleton(executables).AddSingleton(references).AddSingleton(locks).AddSingleton(clock));

    public static IPublicationSlotRestorer Restorer(IWorkflowActivationAuthority authority, IPublicationRecordStore records, IPublicationActivator activator,
        IWorkflowExecutableStore executables, IWorkflowExecutableSourceReferenceStore references, IWorkflowDefinitionVersionStore versions, IDistributedLockProvider locks,
        TimeProvider clock) =>
        Resolve<IPublicationSlotRestorer>(services => services.AddSingleton(authority).AddSingleton(records).AddSingleton(activator)
            .AddSingleton(executables).AddSingleton(references).AddSingleton(versions).AddSingleton(locks).AddSingleton(clock));

    private static T Resolve<T>(Action<IServiceCollection> compose) where T : notnull
    {
        var services = new ServiceCollection();
        compose(services);
        new WorkflowsPublishingApiFeature().ConfigureServices(services);
        return services.BuildServiceProvider().GetRequiredService<T>();
    }
}
