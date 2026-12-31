using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Dashboard.Retained;

/// <summary>Selects the reader used by the workflow portfolio.</summary>
public static class WorkflowPortfolioRegistration
{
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
