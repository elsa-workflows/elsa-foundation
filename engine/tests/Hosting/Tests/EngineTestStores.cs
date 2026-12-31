using Microsoft.Data.Sqlite;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>The empty databases of one test: the engine's own store and the Runtime store, which can also share one.</summary>
internal sealed class EngineTestStores : IAsyncDisposable
{
    private readonly DirectoryInfo? _directory;
    private readonly ServerTestDatabase[] _databases;

    private EngineTestStores(DirectoryInfo directory)
    {
        _directory = directory;
        _databases = [];
        Provider = "Sqlite";
        FoundationPath = Path.Combine(directory.FullName, "foundation.db");
        Runtime = new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory.FullName, "runtime.db"), Pooling = false }.ToString();
    }

    private EngineTestStores(ServerTestDatabase foundation, ServerTestDatabase runtime)
    {
        _databases = foundation == runtime ? [foundation] : [foundation, runtime];
        Provider = ServerTestDatabase.Provider;
        Foundation = foundation.ConnectionString;
        Runtime = runtime.ConnectionString;
    }

    public string Provider { get; }

    /// <summary>The engine store's file on SQLite, otherwise null.</summary>
    public string? FoundationPath { get; }

    /// <summary>The engine store's connection on a database server, otherwise null.</summary>
    public string? Foundation { get; }

    public string Runtime { get; }

    /// <summary>The tables of the engine store on a database server with a row that holds <paramref name="value"/>.</summary>
    public Task<List<string>> FoundationTablesHoldingAsync(string value, CancellationToken token) => _databases[0].TablesHoldingAsync(value, token);

    public static async Task<EngineTestStores> CreateAsync(bool server, CancellationToken token) => server
        ? new(await ServerTestDatabase.CreateAsync("foundation", token), await ServerTestDatabase.CreateAsync("runtime", token))
        : new(Directory.CreateTempSubdirectory("engine-host-"));

    /// <summary>One database of a server for both stores, so that a start and its first turn can share a commit.</summary>
    public static async Task<EngineTestStores> CreateSharedAsync(CancellationToken token)
    {
        var database = await ServerTestDatabase.CreateAsync("shared", token);
        return new(database, database);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var database in _databases) await database.DisposeAsync();
        _directory?.Delete(recursive: true);
    }
}
