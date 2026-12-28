using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.AI.Persistence.EntityFrameworkCore;

public sealed class AssistantSqliteDbContext(DbContextOptions<AssistantSqliteDbContext> options) : AssistantDbContext(options)
{
    public const string ExpectedProviderName = EfProviderNames.Sqlite;
    protected override void ConfigureProvider(ModelBuilder modelBuilder)
    {
    }
}
