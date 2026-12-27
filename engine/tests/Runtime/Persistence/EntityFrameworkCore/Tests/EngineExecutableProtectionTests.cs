using Elsa.Persistence.EntityFrameworkCore.Tests;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

public sealed class EngineExecutableProtectionTests
{
    [Fact]
    public async Task Sqlite_activation_switches_keep_one_protection_row_per_artifact()
    {
        await using var database = new TemporarySqliteDatabase("engine-executable-protection");
        await using var context = new RuntimeSqliteDbContext(new DbContextOptionsBuilder<RuntimeSqliteDbContext>().UseSqlite(database.ConnectionString).Options);
        await EngineExecutableProtectionContract.RunAsync(context);
    }
}
