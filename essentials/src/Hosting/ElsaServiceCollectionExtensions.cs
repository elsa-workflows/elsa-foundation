using CShells.DependencyInjection;
using CShells.Lifecycle;
using Elsa.Persistence.EntityFramework.HostMigration;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Hosting;

/// <summary>Adds Elsa to an app.</summary>
public static class ElsaServiceCollectionExtensions
{
    /// <summary>
    /// Adds Elsa to this app. It starts and stops with the host, and an app applies its database migrations with
    /// <see cref="ElsaMigrationHostExtensions.MigrateElsaAsync"/>.
    /// </summary>
    /// <example><code>services.AddElsa(elsa => elsa.UseEmbedded().UseSqlite("Data Source=app.db").AddWorkflow&lt;OrderWorkflow&gt;());</code></example>
    public static IServiceCollection AddElsa(this IServiceCollection services, Action<ElsaBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(IShellRegistry)))
            throw new InvalidOperationException("Elsa is already added to this app. Call AddElsa once, and not together with AddCShells.");

        var builder = new ElsaBuilder(services);
        configure(builder);
        var shell = builder.BuildShell();

        services.AddCShells(shells => shells.WithAssemblies(EmbeddedShell.FeatureAssemblies).AddShell(EmbeddedShell.Name, shell));
        services.AddElsaMigrations();
        services.AddSingleton<IWorkflowRunner, WorkflowRunner>();
        services.AddHostedService<StartElsa>();
        return services;
    }
}
