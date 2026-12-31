using Elsa.Events.Core.Contracts;
using Elsa.Workflows.Dashboard.Core.Portfolio;
using Elsa.Workflows.Dashboard.Core.RunHealth;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Dashboard.Core;

public static class WorkflowDashboardRegistration
{
    /// <summary>Registers scoped portfolio and run health queries without HTTP or shell services.</summary>
    public static IServiceCollection AddWorkflowDashboard(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOptions<WorkflowPortfolioOptions>();
        services.TryAddScoped<IWorkflowPortfolioDataSource, UnavailableWorkflowPortfolioDataSource>();
        services.TryAddScoped<IWorkflowPortfolioService>(provider => new WorkflowPortfolioService(
            provider.GetRequiredService<IWorkflowPortfolioDataSource>(),
            provider.GetRequiredService<IInlineEventPublisher>(),
            provider.GetRequiredService<IOptions<WorkflowPortfolioOptions>>().Value,
            provider.GetService<TimeProvider>()));
        services.TryAddScoped<IWorkflowRunHealthDataSource, RetainedWorkflowRunHealthDataSource>();
        services.TryAddScoped<IWorkflowRunHealthService, WorkflowRunHealthService>();
        return services;
    }

    /// <summary>
    /// Selects one scoped reader. Repeating the same selection has no effect. Only the built-in
    /// unavailable reader may be replaced. Keyed readers are independent of this choice.
    /// </summary>
    public static IServiceCollection UseWorkflowPortfolioDataSource<TSource>(this IServiceCollection services)
        where TSource : class, IWorkflowPortfolioDataSource
    {
        ArgumentNullException.ThrowIfNull(services);

        var readers = services.Where(descriptor =>
            descriptor.ServiceType == typeof(IWorkflowPortfolioDataSource) && !descriptor.IsKeyedService).ToArray();

        if (readers.Length != 0)
        {
            if (readers is not [{ Lifetime: ServiceLifetime.Scoped } current])
                throw new InvalidOperationException("The workflow portfolio requires a single scoped data source.");
            if (current.ImplementationType == typeof(TSource))
                return services;
            if (current.ImplementationType != typeof(UnavailableWorkflowPortfolioDataSource))
                throw new InvalidOperationException("The workflow portfolio already has an explicit data source. Select only one reader.");

            services.Remove(current);
        }

        return services.AddScoped<IWorkflowPortfolioDataSource, TSource>();
    }
}
