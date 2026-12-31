using Elsa.AI.Core.Capabilities;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Tools;
using Elsa.Studio.Dashboard.Core.Authoring;
using Elsa.Studio.Dashboard.Core.Query;
using Elsa.Studio.Dashboard.Core.Resources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.AI.Dashboard;

public static class DashboardAuthoringRegistration
{
    private static readonly ServiceDescriptor DefaultAuthoring = ServiceDescriptor.Scoped<IDashboardAuthoringService, AssistantDashboardAuthoringService>();

    /// <summary>Adds Dashboard authoring to an assistant and Dashboard services supplied by the host.</summary>
    public static IServiceCollection AddDashboardAuthoring(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (Registrations<IDashboardAuthoringService>(services).Skip(1).Any())
            throw MultipleSelections();

        services.TryAdd(DefaultAuthoring);
        services.TryAddScoped<DashboardAssistantAccess>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantContextProvider, DashboardAuthoringContextProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAssistantCapabilityProvider, DashboardAssistantCapabilityProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantTool, DashboardDatasetTool>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantTool, DashboardQuestionTool>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssistantTool, DashboardClarificationTool>());
        return services;
    }

    /// <summary>Selects one scoped authoring service before or after adding the default.</summary>
    public static IServiceCollection UseDashboardAuthoringService<TService>(this IServiceCollection services)
        where TService : class, IDashboardAuthoringService
    {
        ArgumentNullException.ThrowIfNull(services);
        var authors = Registrations<IDashboardAuthoringService>(services).ToArray();
        if (authors.Length > 1 || authors is [var current] && current != DefaultAuthoring)
            throw MultipleSelections();

        services.Remove(DefaultAuthoring);
        return services.AddScoped<IDashboardAuthoringService, TService>();
    }

    /// <summary>Checks the completed Dashboard registrations without constructing request services.</summary>
    public static void ValidateDashboardAuthoring(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        RequireSingle<IDashboardAuthoringService>(services);
        RequireSingle<IDashboardActorContext>(services);
        RequireSingle<IDashboardQueryService>(services);
        RequireSingle<IDashboardResourceService>(services);
    }

    private static void RequireSingle<TService>(IServiceCollection services)
    {
        if (Registrations<TService>(services).Count() != 1)
            throw new InvalidOperationException($"Dashboard assistant requires exactly one {typeof(TService).Name} registration.");
    }

    private static IEnumerable<ServiceDescriptor> Registrations<TService>(IServiceCollection services) =>
        services.Where(descriptor => !descriptor.IsKeyedService && descriptor.ServiceType == typeof(TService));

    private static InvalidOperationException MultipleSelections() =>
        new($"Multiple selections of {nameof(IDashboardAuthoringService)} are not supported.");
}
