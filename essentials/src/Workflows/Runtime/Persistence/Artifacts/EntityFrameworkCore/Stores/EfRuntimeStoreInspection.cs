using System.Data.Common;
using Elsa.Persistence.EntityFramework;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

internal sealed class EfRuntimeStoreInspection(RuntimeDbContext context) : IRuntimeStoreInspection
{
    async Task<bool> IRuntimeStoreInspection.OverlapsKernelAsync(string? sqlitePath, string? postgresConnection, CancellationToken token)
    {
        // Compare configured destinations even before an empty database or file has any marker.
        var runtime = context.Database.GetDbConnection();
        if (context.Database.ProviderName == EfProviderNames.Sqlite && sqlitePath is not null &&
            string.Equals(ResolvedPath(runtime.DataSource), ResolvedPath(sqlitePath),
                OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
            return true;
        if (context.Database.ProviderName == EfProviderNames.PostgreSql && postgresConnection is not null)
        {
            await using var kernel = DbProviderFactories.GetFactory(runtime)?.CreateConnection()
                ?? throw new InvalidOperationException("The selected Runtime store cannot verify worker store separation.");
            kernel.ConnectionString = postgresConnection;
            if (string.Equals(runtime.Database, kernel.Database, StringComparison.Ordinal))
            {
                if (string.Equals(runtime.DataSource, kernel.DataSource, StringComparison.OrdinalIgnoreCase)) return true;
                // Two addresses can reach the same PostgreSQL database. Check only our own live session.
                await kernel.OpenAsync(token);
                await using var transaction = await kernel.BeginTransactionAsync(token);
                await using var session = kernel.CreateCommand();
                session.Transaction = transaction;
                session.CommandText = "SELECT pid, backend_start FROM pg_catalog.pg_stat_activity WHERE pid = pg_backend_pid()";
                await using var reader = await session.ExecuteReaderAsync(token);
                if (!await reader.ReadAsync(token))
                    throw new InvalidOperationException("The selected Runtime store cannot verify worker store separation.");
                var pid = reader.GetInt32(0);
                var started = reader.GetDateTime(1);
                if (await context.Database.SqlQuery<bool>(
                    $"SELECT EXISTS(SELECT 1 FROM pg_catalog.pg_stat_activity WHERE pid = {pid} AND datname = current_database() AND (backend_start IS NULL OR backend_start = {started})) AS \"Value\"")
                    .SingleAsync(token)) return true;
            }
        }

        // A Runtime connection might instead point to a different installed Actor store, including a stock one.
        if (!await context.GetService<IRelationalDatabaseCreator>().ExistsAsync(token)) return false;
        FormattableString query = context.Database.ProviderName switch
        {
            EfProviderNames.Sqlite => $"SELECT EXISTS(SELECT 1 FROM main.sqlite_schema WHERE type = 'table' AND name COLLATE NOCASE IN ('KernelStoreVersions','FoundationWorkerAssignments')) AS \"Value\"",
            EfProviderNames.PostgreSql => $"SELECT EXISTS(SELECT 1 FROM pg_catalog.pg_class WHERE relkind IN ('r','p') AND relname IN ('KernelStoreVersions','FoundationWorkerAssignments')) AS \"Value\"",
            _ => throw new InvalidOperationException("The selected Runtime store cannot verify worker store separation.")
        };
        return await context.Database.SqlQuery<bool>(query).SingleAsync(token);
    }

    private static string ResolvedPath(string path)
    {
        // The last segment may not exist yet. Resolve parent links before either role creates a file.
        var absolute = Path.GetFullPath(path);
        var resolved = Path.GetPathRoot(absolute)!;
        foreach (var segment in absolute[resolved.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            resolved = Path.Join(resolved, segment);
            FileSystemInfo entry = Directory.Exists(resolved) ? new DirectoryInfo(resolved) : new FileInfo(resolved);
            if (entry.LinkTarget is not null)
                resolved = entry.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? throw new IOException("Cannot resolve database path.");
        }
        return resolved;
    }
}
