using CShells.Configuration;
using Elsa.Locking.FileSystem;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Microsoft.Data.Sqlite;

namespace Elsa.Hosting;

internal static class SqliteDatabase
{
    public static Action<ShellBuilder> Configure(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var connection = new SqliteConnectionStringBuilder(connectionString);
        var file = connection.DataSource;
        if (file.Length == 0 || connection.Mode == SqliteOpenMode.Memory || file.StartsWith(':') ||
            file.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || file.StartsWith('|'))
            throw new ArgumentException("UseSqlite needs a connection string with the path of a database file, such as 'Data Source=app.db'.", nameof(connectionString));
        // The engine opens its file by path alone, so a password would protect only one of the two files.
        if (connection.Password.Length > 0)
            throw new ArgumentException("UseSqlite does not support a password.", nameof(connectionString));

        return shell => shell
            .WithFeature<RuntimeArtifactsEntityFrameworkCoreFeature>(feature =>
            {
                feature.Provider = "Sqlite";
                feature.ConnectionString = connectionString;
                feature.RecoveryContinuationSigningKey = EmbeddedShell.PagingKey;
            })
            .WithFeature<WorkflowsRuntimeKernelInProcessHostingFeature>(feature =>
            {
                feature.Provider = "SQLite";
                feature.SqlitePath = Path.ChangeExtension(file, "engine" + Path.GetExtension(file));
            })
            .WithFeature<FileSystemLockingFeature>(feature => feature.LocksFolderPath = Path.ChangeExtension(file, "locks"));
    }
}
