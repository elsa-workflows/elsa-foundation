using Microsoft.Data.Sqlite;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>Two separate empty databases for one test: the kernel's own store and the Runtime store.</summary>
internal sealed class KernelTestStores : IAsyncDisposable
{
    private readonly DirectoryInfo? _directory;
    private readonly PostgresTestDatabase[] _databases;

    private KernelTestStores(DirectoryInfo directory)
    {
        _directory = directory;
        _databases = [];
        Provider = "Sqlite";
        FoundationPath = Path.Combine(directory.FullName, "foundation.db");
        Runtime = new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory.FullName, "runtime.db"), Pooling = false }.ToString();
    }

    private KernelTestStores(PostgresTestDatabase foundation, PostgresTestDatabase runtime)
    {
        _databases = [foundation, runtime];
        Provider = "PostgreSql";
        Foundation = foundation.ConnectionString;
        Runtime = runtime.ConnectionString;
    }

    public string Provider { get; }

    /// <summary>The kernel store's file on SQLite, otherwise null.</summary>
    public string? FoundationPath { get; }

    /// <summary>The kernel store's connection on PostgreSQL, otherwise null.</summary>
    public string? Foundation { get; }

    public string Runtime { get; }

    public static async Task<KernelTestStores> CreateAsync(bool postgres, CancellationToken token) => postgres
        ? new(await PostgresTestDatabase.CreateAsync("foundation", token), await PostgresTestDatabase.CreateAsync("runtime", token))
        : new(Directory.CreateTempSubdirectory("kernel-host-"));

    public async ValueTask DisposeAsync()
    {
        foreach (var database in _databases) await database.DisposeAsync();
        _directory?.Delete(recursive: true);
    }
}
