using Elsa.Foundation.Identity.Persistence.EntityFrameworkCore.Configuration;
using Elsa.Foundation.Identity.Persistence.EntityFrameworkCore.Entities;
using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Foundation.Identity.Persistence.EntityFrameworkCore;

/// <summary>Provider-neutral model for the two Identity provider-configuration storage units.</summary>
public abstract class IdentityProviderConfigurationDbContext(DbContextOptions options) : DbContext(options)
{
    internal DbSet<TenantProviderConfigurationEntity> TenantProviderConfigurations => Set<TenantProviderConfigurationEntity>();
    internal DbSet<GlobalProviderConfigurationEntity> GlobalProviderConfigurations => Set<GlobalProviderConfigurationEntity>();

    protected abstract string ExpectedProviderNameValue { get; }

    /// <summary>Fails closed when a host binds a derived context to the wrong provider engine.</summary>
    public void EnsureProviderBinding() => EfProviderGuard.Ensure(this, ExpectedProviderNameValue);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // The host's optional schema; nothing changes when none is configured.
        modelBuilder.HasElsaDefaultSchema(this);
        modelBuilder.ApplyConfiguration(new TenantProviderConfigurationEntityConfiguration());
        modelBuilder.ApplyConfiguration(new GlobalProviderConfigurationEntityConfiguration());
        modelBuilder.MapSchemaFinalization(IdentityProviderConfigurationEfModule.HistoryModuleName);
        ConfigureProvider(modelBuilder);
        modelBuilder.IndexSchemaVersionStamps();
    }

    protected abstract void ConfigureProvider(ModelBuilder modelBuilder);

    /// <summary>
    /// The string columns this module compares in SQL: the row identity and the tenant/provider lookup
    /// keys every read matches on. <c>SettingsJson</c> is absent; it is deserialized in .NET.
    /// </summary>
    private static readonly string[] OrdinallyComparedColumns =
    [
        "Id", "TenantId", "TenantLookupKey", "Provider", "ProviderLookupKey"
    ];

    /// <summary>Binds this module's ordinal columns to <paramref name="providerName"/>'s binary collation, per column.</summary>
    protected static void ApplyOrdinalCollation(ModelBuilder modelBuilder, string providerName) =>
        EfOrdinalCollation.Apply(modelBuilder, providerName, OrdinallyComparedColumns);
}
