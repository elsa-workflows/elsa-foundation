using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Configuration;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Elsa.Persistence.EntityFramework;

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
    internal DbSet<RuntimeKernelScheduleOccurrenceEntity> KernelScheduleOccurrences => Set<RuntimeKernelScheduleOccurrenceEntity>();
    internal DbSet<RuntimeKernelScheduleControlEntity> KernelScheduleControls => Set<RuntimeKernelScheduleControlEntity>();
    internal DbSet<RuntimeKernelEventPublicationEntity> KernelEventPublications => Set<RuntimeKernelEventPublicationEntity>();
    internal DbSet<RuntimeKernelScheduleCutoverEntity> KernelScheduleCutovers => Set<RuntimeKernelScheduleCutoverEntity>();
    internal DbSet<RuntimeKernelScheduleControlScanEntity> KernelScheduleControlScans => Set<RuntimeKernelScheduleControlScanEntity>();
    internal DbSet<RuntimeKernelExecutablePinEntity> KernelExecutablePins => Set<RuntimeKernelExecutablePinEntity>();
    internal DbSet<RuntimeKernelExecutablePinScanEntity> KernelExecutablePinScans => Set<RuntimeKernelExecutablePinScanEntity>();
    internal DbSet<RuntimeKernelExecutableProtectionEntity> KernelExecutableProtections => Set<RuntimeKernelExecutableProtectionEntity>();
    internal DbSet<WorkflowExecutableDependencyEntity> WorkflowExecutableDependencies => Set<WorkflowExecutableDependencyEntity>();

    public DbSet<WorkflowExecutableEntity> WorkflowExecutables => Set<WorkflowExecutableEntity>();
    public DbSet<WorkflowExecutableCoordinationEntity> WorkflowExecutableCoordinations => Set<WorkflowExecutableCoordinationEntity>();
    public DbSet<WorkflowExecutableRootWriteLeaseEntity> WorkflowExecutableRootWriteLeases => Set<WorkflowExecutableRootWriteLeaseEntity>();
    public DbSet<ExecutableActivityTemplateEntity> ExecutableActivityTemplates => Set<ExecutableActivityTemplateEntity>();
    public DbSet<ExecutableActivityTemplateHashClaimEntity> ExecutableActivityTemplateHashClaims => Set<ExecutableActivityTemplateHashClaimEntity>();
    public DbSet<WorkflowExecutableSourceReferenceEntity> WorkflowExecutableSourceReferences => Set<WorkflowExecutableSourceReferenceEntity>();
    public DbSet<WorkflowTestScopeEntity> WorkflowTestScopes => Set<WorkflowTestScopeEntity>();
    public DbSet<RuntimePostCommitOutboxEntity> RuntimePostCommitOutbox => Set<RuntimePostCommitOutboxEntity>();
    public DbSet<WorkflowTriggerBindingEntity> WorkflowTriggerBindings => Set<WorkflowTriggerBindingEntity>();
    public DbSet<WorkflowTriggerBindingProjectionStateEntity> WorkflowTriggerBindingProjectionStates => Set<WorkflowTriggerBindingProjectionStateEntity>();
    public DbSet<WorkflowActivationSlotEntity> WorkflowActivationSlots => Set<WorkflowActivationSlotEntity>();
    public DbSet<RecurringTriggerScheduleEntity> RecurringTriggerSchedules => Set<RecurringTriggerScheduleEntity>();
    public DbSet<RecurringTriggerScheduleProjectionStateEntity> RecurringTriggerScheduleProjectionStates => Set<RecurringTriggerScheduleProjectionStateEntity>();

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
        modelBuilder.ApplyConfiguration(new RuntimeKernelScheduleOccurrenceEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RuntimeKernelScheduleControlEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RuntimeKernelEventPublicationEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RuntimeKernelScheduleControlScanEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RuntimeKernelScheduleCutoverEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RuntimeKernelExecutablePinEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RuntimeKernelExecutablePinScanEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RuntimeKernelExecutableProtectionEntityConfiguration());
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
