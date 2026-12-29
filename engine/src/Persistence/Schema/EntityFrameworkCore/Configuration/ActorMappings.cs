using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Configuration;

/// <summary>The rows for owning actors, delivering their messages and committing their turns.</summary>
internal static class ActorMappings
{
    internal static void Apply(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new PartitionConfiguration());
        modelBuilder.ApplyConfiguration(new NodeConfiguration());
        modelBuilder.ApplyConfiguration(new InstanceConfiguration());
        modelBuilder.ApplyConfiguration(new MessageConfiguration());
        modelBuilder.ApplyConfiguration(new SubscriptionConfiguration());
        modelBuilder.ApplyConfiguration(new JournalEntryConfiguration());
        modelBuilder.ApplyConfiguration(new ActorListItemConfiguration());

        modelBuilder.ApplyConfiguration(new ReferenceIssuerConfiguration());
        modelBuilder.ApplyConfiguration(new RootBirthConfiguration());
        modelBuilder.ApplyConfiguration(new StartReceiptConfiguration());
        modelBuilder.ApplyConfiguration(new ExclusiveStartConfiguration());
        modelBuilder.ApplyConfiguration(new DirectReceiptConfiguration());
        modelBuilder.ApplyConfiguration(new ChildCascadeConfiguration());

        modelBuilder.ApplyConfiguration(new WorkerAssignmentConfiguration());
        modelBuilder.ApplyConfiguration(new OperatorReceiptConfiguration());
        modelBuilder.ApplyConfiguration(new ParkSkippedEventConfiguration());
        modelBuilder.ApplyConfiguration(new RetentionPolicyConfiguration());
    }

    internal static void NumberMessages(ModelBuilder modelBuilder, string strategyAnnotation, string columnType) =>
        modelBuilder.Entity<MessageEntity>().Property(x => x.Seq).HasColumnType(columnType).Metadata.RemoveAnnotation(strategyAnnotation);
}
