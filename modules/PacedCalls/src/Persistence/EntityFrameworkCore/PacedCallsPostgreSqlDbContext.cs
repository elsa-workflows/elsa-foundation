using Microsoft.EntityFrameworkCore;

namespace Elsa.PacedCalls.Persistence.EntityFrameworkCore;

public sealed class PacedCallsPostgreSqlDbContext(DbContextOptions<PacedCallsPostgreSqlDbContext> options) : PacedCallsDbContext(options)
{
    protected override void ConfigureProvider(ModelBuilder modelBuilder) =>
        modelBuilder.Model.RemoveAnnotation("Npgsql:ValueGenerationStrategy");
}
