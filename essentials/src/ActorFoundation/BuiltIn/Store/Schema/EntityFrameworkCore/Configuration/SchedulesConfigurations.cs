using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Configuration;

internal sealed class ScheduleOwnerModeConfiguration : IEntityTypeConfiguration<ScheduleOwnerModeEntity>
{
    public void Configure(EntityTypeBuilder<ScheduleOwnerModeEntity> b)
    {
        b.ToTable("FoundationScheduleOwnerMode", t =>
        {
            t.HasCheckConstraint("CK_FoundationScheduleOwnerMode_Singleton", "\"Singleton\" = 1");
        });
        b.HasKey(x => x.Singleton);
        b.Property(x => x.Singleton).ValueGeneratedNever();
        // Unbound until the first host starts its schedule owner.
        b.HasData(new ScheduleOwnerModeEntity { Singleton = 1 });
    }
}

internal sealed class ScheduleRootConfiguration : IEntityTypeConfiguration<ScheduleRootEntity>
{
    public void Configure(EntityTypeBuilder<ScheduleRootEntity> b)
    {
        b.ToTable("FoundationScheduleRoots");
        b.HasKey(x => new { x.Tenant, x.Key });
        b.HasAlternateKey(x => x.Reference);
        b.HasIndex(x => new { x.Tenant, x.Definition, x.Key }, "IX_FoundationScheduleRoots_Definition");
        b.HasOne<RootBirthEntity>().WithMany().HasForeignKey(x => x.Reference).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class ScheduleControlConfiguration : IEntityTypeConfiguration<ScheduleControlEntity>
{
    public void Configure(EntityTypeBuilder<ScheduleControlEntity> b)
    {
        b.ToTable("FoundationScheduleControls");
        b.HasKey(x => new { x.Tenant, x.Key });
        b.HasOne<ScheduleRootEntity>().WithMany().HasForeignKey(x => x.Reference).HasPrincipalKey(x => x.Reference).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class ScheduleLineageConfiguration : IEntityTypeConfiguration<ScheduleLineageEntity>
{
    public void Configure(EntityTypeBuilder<ScheduleLineageEntity> b)
    {
        b.ToTable("FoundationScheduleLineage");
        b.HasKey(x => x.Reference);
        b.HasIndex(x => new { x.Tenant, x.RootReference, x.Retired }, "IX_FoundationScheduleLineage_Cohort");
        b.HasOne<RootBirthEntity>().WithMany().HasForeignKey(x => x.Reference).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<RootBirthEntity>().WithMany().HasForeignKey(x => x.RootReference).OnDelete(DeleteBehavior.NoAction);
    }
}
