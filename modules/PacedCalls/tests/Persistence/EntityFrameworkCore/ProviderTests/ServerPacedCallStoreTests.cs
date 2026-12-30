using Elsa.PacedCalls.Persistence.EntityFrameworkCore.Tests;
using Elsa.Persistence.EntityFrameworkCore.Migrations.ProviderTests;
using Xunit;

namespace Elsa.PacedCalls.Persistence.EntityFrameworkCore.ProviderTests;

public sealed class PostgreSqlPacedCallStoreTests(PostgreSqlDatabase database) : PacedCallStoreTests(database), IClassFixture<PostgreSqlDatabase>;

public sealed class SqlServerPacedCallStoreTests(SqlServerDatabase database) : PacedCallStoreTests(database), IClassFixture<SqlServerDatabase>;

public sealed class MySqlPacedCallStoreTests(MySqlDatabase database) : PacedCallStoreTests(database), IClassFixture<MySqlDatabase>;

public sealed class PostgreSqlDatabase() : ServerDatabase("PostgreSql");

public sealed class SqlServerDatabase() : ServerDatabase("SqlServer");

public sealed class MySqlDatabase() : ServerDatabase("MySql");

/// <summary>One database server for all tests of a class.</summary>
public abstract class ServerDatabase(string provider) : IPacedCallDatabase, IAsyncLifetime
{
    private readonly TaskCompletionSource<string> _ready = new();
    private readonly TaskCompletionSource _finished = new();
    private Task _server = Task.CompletedTask;

    public string Provider => provider;
    public string ConnectionString => _ready.Task.Result;
    public string? SkipReason { get; private set; }

    public async Task InitializeAsync()
    {
        _server = ProviderDatabase.RunAsync(provider, connectionString =>
        {
            _ready.SetResult(connectionString);
            return _finished.Task;
        });
        try
        {
            await await Task.WhenAny(_ready.Task, _server);
        }
        catch (SkipException exception)
        {
            SkipReason = exception.Message;
        }
    }

    public Task DisposeAsync()
    {
        _finished.SetResult();
        return SkipReason is null ? _server : Task.CompletedTask;
    }
}
