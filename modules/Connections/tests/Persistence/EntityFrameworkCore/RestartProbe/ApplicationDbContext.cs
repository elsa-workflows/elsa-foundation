using Microsoft.EntityFrameworkCore;

namespace Elsa.Connections.Persistence.EntityFrameworkCore.RestartProbe;

internal sealed class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ApplicationItem>().HasKey(item => item.Id);
        modelBuilder.AddConnectionsModel(Database.ProviderName!);
    }
}

internal sealed class ApplicationItem
{
    public required string Id { get; init; }
}
