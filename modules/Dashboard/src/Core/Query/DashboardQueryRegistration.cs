using Elsa.Events.Core.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Studio.Dashboard.Core.Query;

public static class DashboardQueryRegistration
{
    private static readonly ServiceDescriptor DefaultQuery = ServiceDescriptor.Scoped<IDashboardQueryService, DashboardQueryService>();

    /// <summary>Registers native queries and contributions without saved resources. Supply an inline event publisher.</summary>
    public static IServiceCollection AddDashboardQueries(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        DashboardRegistration.Check(services, typeof(IDashboardQueryService));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<DashboardQueryLimits>();
        // All scopes share the admission limit. Each lease removes its tenant and subject on release.
        services.TryAddSingleton<DashboardReadGate>();
        services.TryAdd(DefaultQuery);
        services.TryAddEventHandler<DashboardDatasetsCollecting, CollectDashboardDatasets>();
        services.TryAddEventHandler<DashboardQueryValidating, ValidateDashboardQuery>();
        services.TryAddEventHandler<DashboardQueryExecuting, ExecuteDashboardQuery>();
        services.TryAddEventHandler<DashboardQueryDrilling, DrillDashboardQuery>();
        return services;
    }

    /// <summary>Selects a single scoped query implementation before or after adding the defaults.</summary>
    public static IServiceCollection UseDashboardQueryService<TService>(this IServiceCollection services)
        where TService : class, IDashboardQueryService =>
        DashboardRegistration.Select(services, ServiceDescriptor.Scoped<IDashboardQueryService, TService>(), DefaultQuery);
}
