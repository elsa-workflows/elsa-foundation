using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
namespace Elsa.Decisions.Persistence.EntityFrameworkCore;
public sealed class DecisionsPostgreSqlDbContext(DbContextOptions<DecisionsPostgreSqlDbContext> options) : DecisionsDbContext(options)
{
    public const string ExpectedProviderName = EfProviderNames.PostgreSql;
    protected override void ConfigureProvider(ModelBuilder modelBuilder) { modelBuilder.Model.RemoveAnnotation("Npgsql:ValueGenerationStrategy"); }
}
