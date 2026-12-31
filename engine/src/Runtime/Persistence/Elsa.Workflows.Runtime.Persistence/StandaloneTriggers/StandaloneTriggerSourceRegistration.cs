using Elsa.Events.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Workflows.Runtime.Services.Triggers;

internal static class StandaloneTriggerSourceRegistration
{
    internal static void AddServices(IServiceCollection services)
    {
        StandaloneTriggerProviderCompositionValidator.Register(services);
        services.TryAddScoped<ITriggerInputMapper, TriggerInputMapper>();
        services.TryAddScoped<TriggerTargetResolver>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IEventHandler<TriggerTargetModelsDiscovering>, CollectTriggerTargetModels>());
        services.TryAddScoped<TriggerManagementTargets>();
        services.TryAddScoped<IStandaloneTriggerTargetDiscovery, StandaloneTriggerTargetDiscovery>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ITriggerTargetModelSource, NativeTriggerTargetModelSource>());
        services.TryAddScoped<StandaloneTriggerAdmission>();
        services.TryAddScoped<IStandaloneTriggerIngressFactory, StandaloneTriggerIngressFactory>();
        services.TryAddScoped<ITriggerManagementCommitter, ProtectedTriggerManagementCommitter>();
        services.TryAddScoped<IRuntimeIngressTransportObserver>(provider => provider.GetRequiredService<IRuntimeIngressDeliveryStore>() as IRuntimeIngressTransportObserver
            ?? new UnavailableIngressTransportObserver());
        services.TryAddScoped<IWorkflowExecutableInputValidator, WorkflowExecutableInputValidator>();
        services.TryAddScoped<IWorkflowExecutableStartPolicy, AllowWorkflowExecutableStartPolicy>();
        services.AddScoped<StandaloneTriggerDeliveryExecutor>();
        services.AddScoped<IRuntimePostCommitOutboxProcessor, StandaloneTriggerDeliveryProcessor>();
    }
}

internal sealed class UnavailableIngressTransportObserver : IRuntimeIngressTransportObserver;
