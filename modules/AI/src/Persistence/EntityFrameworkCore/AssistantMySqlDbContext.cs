using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.AI.Persistence.EntityFrameworkCore;

public sealed class AssistantMySqlDbContext(DbContextOptions<AssistantMySqlDbContext> options) : AssistantDbContext(options)
{
    public const string ExpectedProviderName = EfProviderNames.MySql;
    protected override void ConfigureProvider(ModelBuilder modelBuilder)
    {
        modelBuilder.Model.SetAnnotation("MySQL:Charset", "utf8mb4");
    }
}
