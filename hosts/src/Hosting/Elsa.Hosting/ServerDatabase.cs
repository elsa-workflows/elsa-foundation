using CShells.Configuration;
using Elsa.Locking.Database;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;

namespace Elsa.Hosting;

internal static class ServerDatabase
{
    public static Action<ShellBuilder> Configure(string provider, string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return shell => shell
            .WithFeature<RuntimeArtifactsEntityFrameworkCoreFeature>(feature =>
            {
                feature.Provider = provider;
                feature.ConnectionString = connectionString;
                feature.RecoveryContinuationSigningKey = EmbeddedShell.PagingKey;
            })
            // Without a connection string of its own the engine shares the one above, so a start commits in one transaction.
            .WithFeature<WorkflowsEngineHostingFeature>(feature => feature.Provider = provider)
            .WithFeature<DatabaseLockingFeature>(feature =>
            {
                feature.Provider = provider;
                feature.ConnectionString = connectionString;
            });
    }
}
