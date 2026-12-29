using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Configuration;

/// <summary>The rows the engine adds for workflow starts, publications, schedules and history.</summary>
internal static class WorkflowMappings
{
    internal static void Apply(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new PreparedStartConfiguration());
        modelBuilder.ApplyConfiguration(new PreparedWaitReceiptConfiguration());
        modelBuilder.ApplyConfiguration(new RootResponseConfiguration());

        modelBuilder.ApplyConfiguration(new PublicEventHostConfiguration());
        modelBuilder.ApplyConfiguration(new EventPublicationConfiguration());
        modelBuilder.ApplyConfiguration(new EventDispatchConfiguration());
        modelBuilder.ApplyConfiguration(new EventLiveReceiptConfiguration());
        modelBuilder.ApplyConfiguration(new EventHorizonConfiguration());
        modelBuilder.ApplyConfiguration(new AuthoredEventHostConfiguration());
        modelBuilder.ApplyConfiguration(new AuthoredEventTransferConfiguration());

        modelBuilder.ApplyConfiguration(new EventStartSlotConfiguration());
        modelBuilder.ApplyConfiguration(new EventStartRegistrationConfiguration());
        modelBuilder.ApplyConfiguration(new EventStartTargetConfiguration());
        modelBuilder.ApplyConfiguration(new PagedEventStartConfiguration());

        modelBuilder.ApplyConfiguration(new ScheduleOwnerModeConfiguration());
        modelBuilder.ApplyConfiguration(new ScheduleRootConfiguration());
        modelBuilder.ApplyConfiguration(new ScheduleControlConfiguration());
        modelBuilder.ApplyConfiguration(new ScheduleLineageConfiguration());

        modelBuilder.ApplyConfiguration(new TerminalOutputConfiguration());
        modelBuilder.ApplyConfiguration(new RecordedValueConfiguration());
        modelBuilder.ApplyConfiguration(new RecordedValueReadConfiguration());
        modelBuilder.ApplyConfiguration(new PlaybackActivityConfiguration());
        modelBuilder.ApplyConfiguration(new PlaybackScopeConfiguration());
        modelBuilder.ApplyConfiguration(new PlaybackGapConfiguration());
    }

    internal static void NumberEvents(ModelBuilder modelBuilder, string strategyAnnotation, string columnType)
    {
        modelBuilder.Entity<EventPublicationEntity>().Property(x => x.Ordinal)
            .HasColumnType(columnType).Metadata.RemoveAnnotation(strategyAnnotation);
        modelBuilder.Entity<EventStartTargetEntity>().Property(x => x.Ordinal)
            .HasColumnType(columnType).Metadata.RemoveAnnotation(strategyAnnotation);
    }
}
