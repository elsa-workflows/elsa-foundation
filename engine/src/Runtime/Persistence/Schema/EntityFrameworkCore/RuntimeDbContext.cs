using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Configuration;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;

/// <summary>
/// Provider-neutral model for every Runtime table: executables and their references, trigger bindings, activation
/// slots, recurring and standalone triggers, the outbox of standalone triggers, user tasks and test scopes. The
/// engine keeps its runs in its own tables. One context, so one migration set and one history table
/// (<see cref="RuntimeEfModule.HistoryModuleName"/>) covers the whole Runtime module.
/// </summary>
public abstract class RuntimeDbContext(DbContextOptions options) : DbContext(options)
{
    internal DbSet<RegisteredWaitAcknowledgmentEntity> RegisteredWaitAcknowledgments => Set<RegisteredWaitAcknowledgmentEntity>();
    internal DbSet<UserTaskEntity> UserTasks => Set<UserTaskEntity>();
    internal DbSet<UserTaskFormEntity> UserTaskForms => Set<UserTaskFormEntity>();
    internal DbSet<StandaloneTriggerEntity> StandaloneTriggers => Set<StandaloneTriggerEntity>();
    internal DbSet<TriggerSubscriptionEntity> TriggerSubscriptions => Set<TriggerSubscriptionEntity>();
    internal DbSet<TriggerMutationEntity> TriggerMutations => Set<TriggerMutationEntity>();
    internal DbSet<RuntimeIngressReservationEntity> IngressReservations => Set<RuntimeIngressReservationEntity>();
    internal DbSet<RuntimeAuthoredEventCohortEntity> AuthoredEventCohorts => Set<RuntimeAuthoredEventCohortEntity>();
    internal DbSet<RuntimeScheduleOccurrenceEntity> EngineScheduleOccurrences => Set<RuntimeScheduleOccurrenceEntity>();
    internal DbSet<RuntimeScheduleControlEntity> EngineScheduleControls => Set<RuntimeScheduleControlEntity>();
    internal DbSet<RuntimeEventPublicationEntity> EngineEventPublications => Set<RuntimeEventPublicationEntity>();
    internal DbSet<RuntimeScheduleCutoverEntity> EngineScheduleCutovers => Set<RuntimeScheduleCutoverEntity>();
    internal DbSet<RuntimeScheduleControlScanEntity> EngineScheduleControlScans => Set<RuntimeScheduleControlScanEntity>();
    internal DbSet<RuntimeExecutablePinEntity> EngineExecutablePins => Set<RuntimeExecutablePinEntity>();
    internal DbSet<RuntimeExecutablePinScanEntity> EngineExecutablePinScans => Set<RuntimeExecutablePinScanEntity>();
    internal DbSet<RuntimeExecutableProtectionEntity> EngineExecutableProtections => Set<RuntimeExecutableProtectionEntity>();
    internal DbSet<WorkflowExecutableDependencyEntity> WorkflowExecutableDependencies => Set<WorkflowExecutableDependencyEntity>();

    internal DbSet<WorkflowExecutableEntity> WorkflowExecutables => Set<WorkflowExecutableEntity>();
    internal DbSet<WorkflowExecutableCoordinationEntity> WorkflowExecutableCoordinations => Set<WorkflowExecutableCoordinationEntity>();
    internal DbSet<WorkflowExecutableRootWriteLeaseEntity> WorkflowExecutableRootWriteLeases => Set<WorkflowExecutableRootWriteLeaseEntity>();
    internal DbSet<ExecutableActivityTemplateEntity> ExecutableActivityTemplates => Set<ExecutableActivityTemplateEntity>();
    internal DbSet<ExecutableActivityTemplateHashClaimEntity> ExecutableActivityTemplateHashClaims => Set<ExecutableActivityTemplateHashClaimEntity>();
    public DbSet<WorkflowExecutableSourceReferenceEntity> WorkflowExecutableSourceReferences => Set<WorkflowExecutableSourceReferenceEntity>();
    internal DbSet<WorkflowTestScopeEntity> WorkflowTestScopes => Set<WorkflowTestScopeEntity>();
    internal DbSet<RuntimePostCommitOutboxEntity> RuntimePostCommitOutbox => Set<RuntimePostCommitOutboxEntity>();
    internal DbSet<WorkflowTriggerBindingEntity> WorkflowTriggerBindings => Set<WorkflowTriggerBindingEntity>();
    internal DbSet<WorkflowTriggerBindingProjectionStateEntity> WorkflowTriggerBindingProjectionStates => Set<WorkflowTriggerBindingProjectionStateEntity>();
    internal DbSet<WorkflowActivationSlotEntity> WorkflowActivationSlots => Set<WorkflowActivationSlotEntity>();
    internal DbSet<RecurringTriggerScheduleEntity> RecurringTriggerSchedules => Set<RecurringTriggerScheduleEntity>();
    internal DbSet<RecurringTriggerScheduleProjectionStateEntity> RecurringTriggerScheduleProjectionStates => Set<RecurringTriggerScheduleProjectionStateEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // The host's optional schema; nothing changes when none is configured.
        modelBuilder.HasElsaDefaultSchema(this);
        modelBuilder.ApplyConfiguration(new RegisteredWaitAcknowledgmentConfiguration());
        modelBuilder.ApplyConfiguration(new UserTaskConfiguration());
        modelBuilder.ApplyConfiguration(new UserTaskFormConfiguration());
        modelBuilder.ApplyConfiguration(new StandaloneTriggerConfiguration());
        modelBuilder.ApplyConfiguration(new TriggerSubscriptionConfiguration());
        modelBuilder.ApplyConfiguration(new TriggerMutationConfiguration());
        modelBuilder.ApplyConfiguration(new RuntimeIngressReservationConfiguration());
        modelBuilder.ApplyConfiguration(new RuntimeAuthoredEventCohortConfiguration());
        modelBuilder.ApplyConfiguration(new RuntimeScheduleOccurrenceEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RuntimeScheduleControlEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RuntimeEventPublicationEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RuntimeScheduleControlScanEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RuntimeScheduleCutoverEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RuntimeExecutablePinEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RuntimeExecutablePinScanEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RuntimeExecutableProtectionEntityConfiguration());
        modelBuilder.ApplyConfiguration(new WorkflowExecutableEntityConfiguration());
        modelBuilder.ApplyConfiguration(new WorkflowExecutableCoordinationEntityConfiguration());
        modelBuilder.ApplyConfiguration(new WorkflowExecutableDependencyEntityConfiguration());
        modelBuilder.ApplyConfiguration(new WorkflowExecutableRootWriteLeaseEntityConfiguration());
        modelBuilder.ApplyConfiguration(new ExecutableActivityTemplateEntityConfiguration());
        modelBuilder.ApplyConfiguration(new ExecutableActivityTemplateHashClaimEntityConfiguration());
        modelBuilder.ApplyConfiguration(new WorkflowExecutableSourceReferenceEntityConfiguration());
        modelBuilder.ApplyConfiguration(new WorkflowTestScopeEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RuntimePostCommitOutboxEntityConfiguration());
        modelBuilder.ApplyConfiguration(new WorkflowTriggerBindingEntityConfiguration());
        modelBuilder.ApplyConfiguration(new WorkflowTriggerBindingProjectionStateEntityConfiguration());
        modelBuilder.ApplyConfiguration(new WorkflowActivationSlotEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RecurringTriggerScheduleEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RecurringTriggerScheduleProjectionStateEntityConfiguration());
        modelBuilder.MapSchemaFinalization(RuntimeEfModule.HistoryModuleName);
        ConfigureProvider(modelBuilder);
        // Installed unconditionally, so this context reads a frame whatever wrote it. Nothing here enables an
        // encoder: with no codec configured these columns are written exactly as they were before.
        modelBuilder.UseElsaPayloadColumns(
            this,
            "ContentJson");
        modelBuilder.IndexSchemaVersionStamps();
    }

    protected abstract void ConfigureProvider(ModelBuilder modelBuilder);
}
