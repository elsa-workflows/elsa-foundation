using Elsa.Foundation.Identity.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.Foundation.Identity.Persistence.EntityFrameworkCore.Configuration;

internal static class ProviderConfigurationEntityConfiguration
{
    public static void Configure<TEntity>(EntityTypeBuilder<TEntity> builder, string tableName, bool tenantRequired)
        where TEntity : ProviderConfigurationEntity
    {
        builder.ToTable(tableName);
        builder.HasKey(record => record.Id);
        builder.Property(record => record.Id).HasMaxLength(64).IsRequired();
        var encodedLength = IdentityProviderConfigurationCanonicalizer.MaximumIdentityLength * 2 * 2;
        builder.Property(record => record.TenantId).HasMaxLength(encodedLength).HasConversion(value => value == null ? null : IdentityEntityFrameworkUtf16Codec.Encode(value), value => value == null ? null : IdentityEntityFrameworkUtf16Codec.Decode(value)).IsRequired(tenantRequired);
        builder.Property(record => record.TenantLookupKey).HasMaxLength(encodedLength).HasConversion(value => value == null ? null : IdentityEntityFrameworkUtf16Codec.Encode(value), value => value == null ? null : IdentityEntityFrameworkUtf16Codec.Decode(value)).IsRequired(tenantRequired);
        builder.Property(record => record.Provider).HasMaxLength(encodedLength).HasConversion(value => IdentityEntityFrameworkUtf16Codec.Encode(value), value => IdentityEntityFrameworkUtf16Codec.Decode(value)).IsRequired();
        builder.Property(record => record.ProviderLookupKey).HasMaxLength(encodedLength).HasConversion(value => IdentityEntityFrameworkUtf16Codec.Encode(value), value => IdentityEntityFrameworkUtf16Codec.Decode(value)).IsRequired();
        builder.Property(record => record.Kind).HasConversion(value => IdentityEntityFrameworkUtf16Codec.Encode(value), value => IdentityEntityFrameworkUtf16Codec.Decode(value)).IsRequired();
        builder.Property(record => record.Enabled).IsRequired();
        builder.Property(record => record.IsDefault).IsRequired();
        builder.Property(record => record.PermissionPropagation).IsRequired();
        builder.Property(record => record.SettingsJson).IsRequired();
        builder.Property(record => record.Revision).IsRequired().IsConcurrencyToken();
        builder.Property(record => record.SchemaVersion).HasMaxLength(32).IsRequired();
    }
}

internal sealed class TenantProviderConfigurationEntityConfiguration : IEntityTypeConfiguration<TenantProviderConfigurationEntity>
{
    public void Configure(EntityTypeBuilder<TenantProviderConfigurationEntity> builder)
    {
        ProviderConfigurationEntityConfiguration.Configure(builder, IdentityProviderConfigurationEfModule.TenantTableName, tenantRequired: true);
    }
}

internal sealed class GlobalProviderConfigurationEntityConfiguration : IEntityTypeConfiguration<GlobalProviderConfigurationEntity>
{
    public void Configure(EntityTypeBuilder<GlobalProviderConfigurationEntity> builder)
    {
        ProviderConfigurationEntityConfiguration.Configure(builder, IdentityProviderConfigurationEfModule.GlobalTableName, tenantRequired: false);
    }
}
