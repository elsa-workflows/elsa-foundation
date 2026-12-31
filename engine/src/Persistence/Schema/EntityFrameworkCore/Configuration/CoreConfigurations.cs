using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Configuration;

internal sealed class StoreVersionConfiguration : IEntityTypeConfiguration<StoreVersionEntity>
{
    public void Configure(EntityTypeBuilder<StoreVersionEntity> b)
    {
        b.ToTable("elsa_engine_store_version");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.HasData(Version(1));
    }

    internal static StoreVersionEntity Version(int id) => new()
    {
        Id = id,
        StoreSchema = EngineEfModule.StoreSchema,
        MessageProtocol = EngineEfModule.MessageProtocol,
        JournalCodec = EngineEfModule.JournalCodec
    };
}
