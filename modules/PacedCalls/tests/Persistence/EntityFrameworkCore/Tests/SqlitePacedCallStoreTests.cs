using Xunit;

namespace Elsa.PacedCalls.Persistence.EntityFrameworkCore.Tests;

public sealed class SqlitePacedCallStoreTests(SqliteDatabase database) : PacedCallStoreTests(database), IClassFixture<SqliteDatabase>;

public sealed class SqliteDatabase : IPacedCallDatabase, IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"paced-calls-{Guid.NewGuid():N}.db");

    public string Provider => "Sqlite";
    public string ConnectionString => $"Data Source={_path};Pooling=False";
    public string? SkipReason => null;

    public void Dispose() => File.Delete(_path);
}
