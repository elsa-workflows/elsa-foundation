using Microsoft.EntityFrameworkCore;

namespace Elsa.PacedCalls.Persistence.EntityFrameworkCore;

public sealed class PacedCallsMySqlDbContext(DbContextOptions<PacedCallsMySqlDbContext> options) : PacedCallsDbContext(options)
{
    protected override void ConfigureProvider(ModelBuilder modelBuilder) =>
        modelBuilder.Model.SetAnnotation("MySQL:Charset", "utf8mb4");
}
