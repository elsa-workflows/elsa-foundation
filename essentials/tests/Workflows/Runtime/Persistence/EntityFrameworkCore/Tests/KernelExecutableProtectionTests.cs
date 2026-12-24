using Elsa.Persistence.EntityFramework.Tests;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

public sealed class KernelExecutableProtectionTests
{
    [Fact]
    public async Task Sqlite_activation_switches_keep_one_protection_row_per_artifact()
    {
        await using var database = new TemporarySqliteDatabase("kernel-executable-protection");
        await using var context = new RuntimeSqliteDbContext(new DbContextOptionsBuilder<RuntimeSqliteDbContext>().UseSqlite(database.ConnectionString).Options);
        await KernelExecutableProtectionContract.RunAsync(context);
    }
}
