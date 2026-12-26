using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Configuration;

internal static class RuntimeOperationalStateEntityConfigurationHelpers
{
    public static void ConfigureCommon<T>(EntityTypeBuilder<T> b, string tableName) where T : class
    {
        b.ToTable(tableName);
        b.Property("ScopeKey").HasMaxLength(RuntimeOperationalStateEfModule.ScopeProjectionMaximumLength).IsRequired();
        b.Property("ScopeKeyHash").HasMaxLength(64).IsRequired();
        b.Property("ContentJson").IsRequired();
        b.Property("SchemaVersion").HasMaxLength(32).IsRequired();
        b.Property("Revision").IsConcurrencyToken().IsRequired();
    }

    public static void ConfigureIdentity<T>(EntityTypeBuilder<T> b, string property, bool nullable = false) where T : class
    {
        b.Property(property).HasMaxLength(RuntimeOperationalStateEfModule.IdentityProjectionMaximumLength);
        if (!nullable) b.Property(property).IsRequired();
    }

    public static void ConfigureHash<T>(EntityTypeBuilder<T> b, string property, bool nullable = false) where T : class
    {
        b.Property(property).HasMaxLength(64);
        if (!nullable) b.Property(property).IsRequired();
    }

    public static void ConfigureOrder<T>(EntityTypeBuilder<T> b, string property, bool nullable = false) where T : class
    {
        b.Property(property).HasMaxLength(RuntimeOperationalStateEfModule.OrderKeyMaximumLength);
        if (!nullable) b.Property(property).IsRequired();
    }
}
