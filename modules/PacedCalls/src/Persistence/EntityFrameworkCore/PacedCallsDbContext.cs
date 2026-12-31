using Elsa.PacedCalls.Core;
using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Elsa.PacedCalls.Persistence.EntityFrameworkCore;

/// <summary>The paced calls and the gate of each endpoint. Each database has a context of its own, with its own migrations.</summary>
public abstract class PacedCallsDbContext(DbContextOptions options) : DbContext(options), IEfSchemaVersionedContext
{
    /// <summary>The tenant is a matter of storage: a store only ever works for the tenant it was made for.</summary>
    internal const string TenantId = nameof(TenantId);

    internal DbSet<PacedCall> Calls => Set<PacedCall>();
    internal DbSet<EndpointGate> Gates => Set<EndpointGate>();

    EfSchemaChain IEfSchemaVersionedContext.SchemaChain => PacedCallsEfModule.Chain;

    protected override void OnConfiguring(DbContextOptionsBuilder options) => EfSchemaVersionMaterializationInterceptor.EnsureAdded(options);

    // Ticks compare and sort the same way on every database, and lose nothing of the time between two calls.
    protected override void ConfigureConventions(ModelConfigurationBuilder configuration) =>
        configuration.Properties<DateTimeOffset>().HaveConversion<UtcTicksConverter>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasElsaDefaultSchema(this);
        modelBuilder.Entity<EndpointGate>(ConfigureGate);
        modelBuilder.Entity<PacedCall>(ConfigureCall);
        modelBuilder.MapSchemaFinalization(PacedCallsEfModule.HistoryModuleName);
        ConfigureProvider(modelBuilder);
        EfOrdinalCollation.Apply(modelBuilder, Database.ProviderName!);
        modelBuilder.IndexSchemaVersionStamps();
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        EfSchemaVersionMaterializationInterceptor.StampWrites(this);
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    protected virtual void ConfigureProvider(ModelBuilder modelBuilder)
    {
    }

    private static void ConfigureGate(EntityTypeBuilder<EndpointGate> gate)
    {
        gate.ToTable("elsa_paced_endpoints");
        gate.Property<string>(TenantId).HasMaxLength(256);
        gate.Property<string>(EfSchemaVersion.ColumnName).HasMaxLength(32).IsRequired();
        gate.Property(x => x.Endpoint).HasMaxLength(PacedEndpoint.MaxNameLength);
        gate.HasKey(TenantId, nameof(EndpointGate.Endpoint));
    }

    private static void ConfigureCall(EntityTypeBuilder<PacedCall> call)
    {
        call.ToTable("elsa_paced_calls");
        call.Property<string>(TenantId).HasMaxLength(256);
        call.Property<string>(EfSchemaVersion.ColumnName).HasMaxLength(32).IsRequired();
        call.Property(x => x.Id).HasMaxLength(128);
        call.Property(x => x.Endpoint).HasMaxLength(PacedEndpoint.MaxNameLength);
        call.Property(x => x.RunId).HasMaxLength(256);
        call.Property(x => x.WaitId).HasMaxLength(256);
        call.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        call.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(16);
        call.HasKey(TenantId, nameof(PacedCall.Id));
        // The first one finds the next call and the finished ones, the second one those that waited too long.
        // CreatedAt is there to measure the backlog from the first index alone, without reading the rows with their requests.
        call.HasIndex(TenantId, nameof(PacedCall.Status), nameof(PacedCall.Endpoint), nameof(PacedCall.DueAt), nameof(PacedCall.Id), nameof(PacedCall.CreatedAt));
        call.HasIndex(TenantId, nameof(PacedCall.Status), nameof(PacedCall.ExpiresAt));
    }

    private sealed class UtcTicksConverter() : ValueConverter<DateTimeOffset, long>(
        time => time.UtcTicks, ticks => new DateTimeOffset(ticks, TimeSpan.Zero));
}
