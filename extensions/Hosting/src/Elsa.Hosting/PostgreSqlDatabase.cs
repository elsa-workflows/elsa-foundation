using CShells.Configuration;
using Elsa.Locking.Database;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;

namespace Elsa.Hosting;

internal static class PostgreSqlDatabase
{
    private const string Provider = "PostgreSql";

    public static Action<ShellBuilder> Configure(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return shell => shell
            .WithFeature<RuntimeArtifactsEntityFrameworkCoreFeature>(feature =>
            {
                feature.Provider = Provider;
                feature.ConnectionString = connectionString;
                feature.RecoveryContinuationSigningKey = EmbeddedShell.PagingKey;
            })
            // Without a connection string of its own the engine shares the one above, so a start commits in one transaction.
            .WithFeature<WorkflowsRuntimeKernelInProcessHostingFeature>(feature => feature.Provider = Provider)
            .WithFeature<DatabaseLockingFeature>(feature =>
            {
                feature.Provider = Provider;
                feature.ConnectionString = connectionString;
            });
    }
}
