using Elsa.Persistence.EntityFramework;
using Microsoft.EntityFrameworkCore;

namespace Elsa.AI.Persistence.EntityFrameworkCore;

public sealed class AssistantSqlServerDbContext(DbContextOptions<AssistantSqlServerDbContext> options) : AssistantDbContext(options)
{
    public const string ExpectedProviderName = EfProviderNames.SqlServer;
    protected override void ConfigureProvider(ModelBuilder modelBuilder)
    {
    }
}
