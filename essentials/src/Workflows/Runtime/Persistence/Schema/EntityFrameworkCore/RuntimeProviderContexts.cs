using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;

public sealed class RuntimeSqliteDbContext(DbContextOptions<RuntimeSqliteDbContext> options) : RuntimeDbContext(options)
{
    public const string ExpectedProviderName = Elsa.Persistence.EntityFramework.EfProviderNames.Sqlite;
    protected override void ConfigureProvider(ModelBuilder modelBuilder)
    {
        RuntimeProviderModel.ConfigureText(modelBuilder, "TEXT");
        RuntimeProviderModel.ConfigureRouteConvergenceIndex(modelBuilder, includeAnnotation: null);
    }
}

public sealed class RuntimeSqlServerDbContext(DbContextOptions<RuntimeSqlServerDbContext> options) : RuntimeDbContext(options)
{
    public const string ExpectedProviderName = Elsa.Persistence.EntityFramework.EfProviderNames.SqlServer;
    protected override void ConfigureProvider(ModelBuilder modelBuilder)
    {
        RuntimeProviderModel.ConfigureText(modelBuilder, "nvarchar(max)");
        RuntimeProviderModel.ConfigureRouteConvergenceIndex(modelBuilder, includeAnnotation: "SqlServer:Include");
    }
}

public sealed class RuntimePostgreSqlDbContext(DbContextOptions<RuntimePostgreSqlDbContext> options) : RuntimeDbContext(options)
{
    public const string ExpectedProviderName = Elsa.Persistence.EntityFramework.EfProviderNames.PostgreSql;
    protected override void ConfigureProvider(ModelBuilder modelBuilder)
    {
        RuntimeProviderModel.ConfigureText(modelBuilder, "text");
        RuntimeProviderModel.ConfigureRouteConvergenceIndex(modelBuilder, includeAnnotation: "Npgsql:IndexInclude");
    }
}

public sealed class RuntimeMySqlDbContext(DbContextOptions<RuntimeMySqlDbContext> options) : RuntimeDbContext(options)
{
    public const string ExpectedProviderName = Elsa.Persistence.EntityFramework.EfProviderNames.MySql;
    protected override void ConfigureProvider(ModelBuilder modelBuilder)
    {
        RuntimeProviderModel.ConfigureText(modelBuilder, "longtext");
        // No route convergence index: the binding identity columns are declared at 344 characters, and scope hash, type
        // lookup key, activity, lookup key and hash come to more than InnoDB's 3072-byte key limit in utf8mb4, while MySQL
        // has no INCLUDE. Its check keeps one row lookup per active binding of the type, a publish-time count.
    }
}

file static class RuntimeProviderModel
{
    /// <summary>
    /// The covering index of the HTTP route-table convergence check (#2190), which every node runs on an interval: the
    /// projection is answered from the index alone, so a check reads index entries, never rows. A provider with an
    /// INCLUDE annotation carries the projected columns there; elsewhere they join the key.
    /// </summary>
    public static void ConfigureRouteConvergenceIndex(ModelBuilder modelBuilder, string? includeAnnotation)
    {
        var entity = modelBuilder.Entity<WorkflowTriggerBindingEntity>();
        string[] keys = [nameof(WorkflowTriggerBindingEntity.ScopeKeyHash), nameof(WorkflowTriggerBindingEntity.StimulusTypeLookupKey), nameof(WorkflowTriggerBindingEntity.IsActive)];
        string[] projection = [nameof(WorkflowTriggerBindingEntity.StimulusLookupKey), nameof(WorkflowTriggerBindingEntity.StimulusHash)];
        var index = includeAnnotation is null
            ? entity.HasIndex([.. keys, .. projection])
            : entity.HasIndex(keys).HasAnnotation(includeAnnotation, projection);
        index.HasDatabaseName(RuntimeTriggerBindingEfModule.RouteConvergenceIndexName);
    }

    public static void ConfigureText(ModelBuilder modelBuilder, string type)
    {
        modelBuilder.Entity<UserTaskEntity>().Property(row => row.ContentJson).HasColumnType(type);
        modelBuilder.Entity<UserTaskFormEntity>().Property(row => row.ContentJson).HasColumnType(type);
        modelBuilder.Entity<RuntimeKernelScheduleOccurrenceEntity>().Property(row => row.ContentJson).HasColumnType(type);
        modelBuilder.Entity<RuntimeKernelScheduleOccurrenceEntity>().Property(row => row.ScopeKey).HasColumnType(type);
        modelBuilder.Entity<RuntimeKernelScheduleOccurrenceEntity>().Property(row => row.TenantKey).HasColumnType(type);
        modelBuilder.Entity<RuntimeKernelScheduleControlEntity>().Property(row => row.ContentJson).HasColumnType(type);
        modelBuilder.Entity<RuntimeKernelEventPublicationEntity>().Property(row => row.ContentJson).HasColumnType(type);
        modelBuilder.Entity<RuntimeKernelExecutablePinEntity>().Property(row => row.ContentJson).HasColumnType(type);
        modelBuilder.Entity<RuntimeKernelExecutablePinEntity>().Property(row => row.ScopeKey).HasColumnType(type);
        modelBuilder.Entity<RuntimeKernelExecutablePinEntity>().Property(row => row.ArtifactId).HasColumnType(type);
        modelBuilder.Entity<RuntimeKernelExecutableProtectionEntity>().Property(row => row.ScopeKey).HasColumnType(type);
        modelBuilder.Entity<RuntimeKernelExecutableProtectionEntity>().Property(row => row.ArtifactId).HasColumnType(type);
        foreach (var entity in new[] { typeof(WorkflowExecutableEntity), typeof(WorkflowExecutableCoordinationEntity), typeof(ExecutableActivityTemplateEntity), typeof(ExecutableActivityTemplateHashClaimEntity), typeof(WorkflowExecutableSourceReferenceEntity) })
        {
            modelBuilder.Entity(entity).Property("ContentJson").HasColumnType(type);
            modelBuilder.Entity(entity).Property("ScopeKey").HasColumnType(type);
            if (entity == typeof(WorkflowExecutableSourceReferenceEntity))
                modelBuilder.Entity(entity).Property("ScopeKeyOrderKey").HasColumnType(type);
        }
        modelBuilder.Entity<WorkflowExecutableRootWriteLeaseEntity>().Property(row => row.ScopeKey).HasColumnType(type);
        modelBuilder.Entity<WorkflowExecutableRootWriteLeaseEntity>().Property(row => row.LeaseId).HasColumnType(type);
        modelBuilder.Entity<WorkflowTestScopeEntity>().Property(row => row.ContentJson).HasColumnType(type);
        modelBuilder.Entity<RuntimePostCommitOutboxEntity>().Property("ScopeKey").HasColumnType(type);
        modelBuilder.Entity<RuntimePostCommitOutboxEntity>().Property("OutboxItemId").HasColumnType(type);
        modelBuilder.Entity<RuntimePostCommitOutboxEntity>().Property("WorkflowExecutionId").HasColumnType(type);
        modelBuilder.Entity<RuntimePostCommitOutboxEntity>().Property("ContentJson").HasColumnType(type);
        foreach (var entity in new[] { typeof(WorkflowTriggerBindingEntity), typeof(WorkflowTriggerBindingProjectionStateEntity) })
        {
            modelBuilder.Entity(entity).Property("ScopeKey").HasColumnType(type);
            modelBuilder.Entity(entity).Property("ContentJson").HasColumnType(type);
            if (entity == typeof(WorkflowTriggerBindingEntity))
            {
                modelBuilder.Entity(entity).Property("ContentJson").HasColumnType(type);
                modelBuilder.Entity(entity).Property("CorrelationScope").HasColumnType(type);
                modelBuilder.Entity(entity).Property("ActivationId").HasColumnType(type);
                modelBuilder.Entity(entity).Property("SlotId").HasColumnType(type);
            }
        }
        modelBuilder.Entity<WorkflowActivationSlotEntity>().Property("ScopeKey").HasColumnType(type);
        modelBuilder.Entity<WorkflowActivationSlotEntity>().Property("ContentJson").HasColumnType(type);
        modelBuilder.Entity<WorkflowActivationSlotEntity>().Property("SourceKind").HasColumnType(type);
        modelBuilder.Entity<WorkflowActivationSlotEntity>().Property("SourceId").HasColumnType(type);
        modelBuilder.Entity<WorkflowActivationSlotEntity>().Property("ActiveActivationId").HasColumnType(type);
        foreach (var entity in new[] { typeof(RecurringTriggerScheduleEntity), typeof(RecurringTriggerScheduleProjectionStateEntity) })
        {
            modelBuilder.Entity(entity).Property("ScopeKey").HasColumnType(type);
            modelBuilder.Entity(entity).Property("ContentJson").HasColumnType(type);
            if (entity == typeof(RecurringTriggerScheduleEntity))
            {
                modelBuilder.Entity(entity).Property("ExecutableNodeId").HasColumnType(type);
                modelBuilder.Entity(entity).Property("StimulusType").HasColumnType(type);
                modelBuilder.Entity(entity).Property("StimulusHash").HasColumnType(type);
                modelBuilder.Entity(entity).Property("Expression").HasColumnType(type);
                modelBuilder.Entity(entity).Property("ActivationId").HasColumnType(type);
                modelBuilder.Entity(entity).Property("SlotId").HasColumnType(type);
            }
            else
            {
                modelBuilder.Entity(entity).Property("ScheduleIdsJson").HasColumnType(type);
                modelBuilder.Entity(entity).Property("ScheduleFingerprintsJson").HasColumnType(type);
                modelBuilder.Entity(entity).Property("ArtifactId").HasColumnType(type);
            }
        }
    }
}
