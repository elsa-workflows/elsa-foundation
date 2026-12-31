using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Workflows.Engine.Hosting.Tests;

internal static class EngineRuntimeFixture
{
    internal static void Add(IServiceCollection services, string provider, string connection, bool cacheExecutables = false)
    {
        var signingKey = new string('r', 32);
        WorkflowPublicationDefaults.Add(services);
        services.TryAddSingleton<IWorkflowExecutableInputValidator, WorkflowExecutableInputValidator>();
        new RuntimeArtifactsEntityFrameworkCoreFeature
        {
            Provider = provider, ConnectionString = connection, RecoveryContinuationSigningKey = signingKey,
            CacheWorkflowExecutables = cacheExecutables ? true : null
        }.ConfigureServices(services);
        new RuntimePublicationEntityFrameworkCoreFeature().ConfigureServices(services);
        new RuntimeWorkflowTestScopeEntityFrameworkCoreFeature
        {
            Provider = provider, ConnectionString = connection, RecoveryContinuationSigningKey = signingKey
        }.ConfigureServices(services);
    }

    /// <summary>Lets <paramref name="interceptors"/> see the commands of the Runtime store on a database server.</summary>
    internal static void Intercept(IServiceCollection services, params IInterceptor[] interceptors)
    {
        switch (ServerTestDatabase.Provider)
        {
            case "SqlServer": Add<RuntimeSqlServerDbContext>(); break;
            case "MySql": Add<RuntimeMySqlDbContext>(); break;
            default: Add<RuntimePostgreSqlDbContext>(); break;
        }

        void Add<TContext>() where TContext : DbContext => services.ConfigureDbContext<TContext>(options => options.AddInterceptors(interceptors));
    }
}
