using Elsa.Persistence.EntityFramework;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;

// The single, discoverable declaration of this module. EfModuleCatalog.Discover reads this,
// and EfModuleBinding.For derives the registration class's binding from it (#1872).
[assembly: EfModule(
    "Workflows.Runtime",
    typeof(RuntimeDbContext),
    HistoryModule = RuntimeEfModule.HistoryModuleName,
    Sqlite = typeof(RuntimeSqliteDbContext),
    SqlServer = typeof(RuntimeSqlServerDbContext),
    PostgreSql = typeof(RuntimePostgreSqlDbContext),
    MySql = typeof(RuntimeMySqlDbContext),
    DisplayName = "Runtime")]

// Mirrors the [EfModule] name above into elsa-package.json's extensions.efModules (#1881);
// EfModuleDescriptorTests guards that the two never drift apart.
[assembly: ManifestExtension("efModules", "Workflows.Runtime")]

// The schema families this module owns, each at the version its skew check reads. A host's
// readability report is derived from these alone; every family the stores check must be declared
// here, at the version they read; that holds by review until #2606 restores a compiled check. Each names the tables
// whose rows it stamps, so the finalization gate holds every write to its own family's write version.
// RuntimeArtifact names its content-addressed tables, each marked [EfSchemaContentAddressed] with its reason:
// executables and executable activity templates, whose identity is their content hash, and the template hash claims,
// keyed by that hash, which bind it to one template. The post-finalization backfill never rewrites them.
[assembly: EfSchemaFamily(RuntimeActivationSlotEfModule.SchemaFamily, "Workflows.Runtime", RuntimeActivationSlotEfModule.SchemaVersion, Entities = [typeof(WorkflowActivationSlotEntity)])]
[assembly: EfSchemaFamily(RuntimeArtifactEfModule.SchemaFamily, "Workflows.Runtime", RuntimeArtifactEfModule.ScopedPublicationSchemaVersion, Entities = [typeof(WorkflowExecutableEntity), typeof(WorkflowExecutableCoordinationEntity), typeof(WorkflowExecutableRootWriteLeaseEntity), typeof(ExecutableActivityTemplateEntity), typeof(ExecutableActivityTemplateHashClaimEntity), typeof(WorkflowExecutableSourceReferenceEntity)], ContentAddressed = [typeof(WorkflowExecutableEntity), typeof(ExecutableActivityTemplateEntity), typeof(ExecutableActivityTemplateHashClaimEntity)], Upcasters = [typeof(RuntimeScopedPublicationV1Upcaster)])]
[assembly: EfSchemaFamily(RuntimeOperationalStateEfModule.SchemaFamily, "Workflows.Runtime", RuntimeOperationalStateEfModule.StandaloneScheduleSchemaVersion, Entities = [typeof(RecurringTriggerScheduleEntity), typeof(RecurringTriggerScheduleProjectionStateEntity)], Upcasters = [typeof(RuntimeStandaloneScheduleV1Upcaster)])]
[assembly: EfSchemaFamily(RuntimePostCommitOutboxEfModule.SchemaFamily, "Workflows.Runtime", RuntimePostCommitOutboxEfModule.SchemaVersion, Entities = [typeof(RuntimePostCommitOutboxEntity)], Upcasters = [typeof(RuntimePostCommitOutboxV1Upcaster), typeof(RuntimePostCommitOutboxV2Upcaster)], Rewriter = typeof(Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores.RuntimePostCommitOutboxRowRewriter))]
[assembly: EfSchemaFamily(RuntimeTriggerBindingEfModule.SchemaFamily, "Workflows.Runtime", RuntimeTriggerBindingEfModule.SemanticReservationsSchemaVersion, Entities = [typeof(WorkflowTriggerBindingEntity), typeof(WorkflowTriggerBindingProjectionStateEntity)], Upcasters = [typeof(IngressOwnershipV1Upcaster)])]
[assembly: EfSchemaFamily(RuntimeWorkflowTestScopeEfModule.SchemaFamily, "Workflows.Runtime", RuntimeWorkflowTestScopeEfModule.SchemaVersion, Entities = [typeof(WorkflowTestScopeEntity)])]

// Content and integrity columns: see essentials/src/Persistence/EntityFramework/EXTENSION_POINTS.md, "Content and integrity columns".
// The recurring-schedule projection's id sets restate parts of the row's content document, but each is deserialized and
// compared with the upcast content, so each is content too (#2140).
[assembly: EfSchemaContent(RuntimeActivationSlotEfModule.SchemaFamily, typeof(WorkflowActivationSlotEntity), nameof(WorkflowActivationSlotEntity.ContentJson))]
[assembly: EfSchemaContent(RuntimeArtifactEfModule.SchemaFamily, typeof(WorkflowExecutableEntity), nameof(WorkflowExecutableEntity.ContentJson))]
[assembly: EfSchemaContent(RuntimeArtifactEfModule.SchemaFamily, typeof(WorkflowExecutableCoordinationEntity), nameof(WorkflowExecutableCoordinationEntity.ContentJson))]
[assembly: EfSchemaContent(RuntimeArtifactEfModule.SchemaFamily, typeof(ExecutableActivityTemplateEntity), nameof(ExecutableActivityTemplateEntity.ContentJson))]
[assembly: EfSchemaContent(RuntimeArtifactEfModule.SchemaFamily, typeof(ExecutableActivityTemplateHashClaimEntity), nameof(ExecutableActivityTemplateHashClaimEntity.ContentJson))]
[assembly: EfSchemaContent(RuntimeArtifactEfModule.SchemaFamily, typeof(WorkflowExecutableSourceReferenceEntity), nameof(WorkflowExecutableSourceReferenceEntity.ContentJson))]
[assembly: EfSchemaContent(RuntimeOperationalStateEfModule.SchemaFamily, typeof(RecurringTriggerScheduleEntity), nameof(RecurringTriggerScheduleEntity.ContentJson))]
[assembly: EfSchemaContent(RuntimeOperationalStateEfModule.SchemaFamily, typeof(RecurringTriggerScheduleProjectionStateEntity),
    nameof(RecurringTriggerScheduleProjectionStateEntity.ContentJson), nameof(RecurringTriggerScheduleProjectionStateEntity.ScheduleIdsJson),
    nameof(RecurringTriggerScheduleProjectionStateEntity.ScheduleFingerprintsJson))]
[assembly: EfSchemaContent(RuntimePostCommitOutboxEfModule.SchemaFamily, typeof(RuntimePostCommitOutboxEntity), nameof(RuntimePostCommitOutboxEntity.ContentJson))]
[assembly: EfSchemaContent(RuntimeTriggerBindingEfModule.SchemaFamily, typeof(WorkflowTriggerBindingEntity), nameof(WorkflowTriggerBindingEntity.ContentJson))]
[assembly: EfSchemaContent(RuntimeTriggerBindingEfModule.SchemaFamily, typeof(WorkflowTriggerBindingProjectionStateEntity), nameof(WorkflowTriggerBindingProjectionStateEntity.ContentJson))]
[assembly: EfSchemaContent(RuntimeWorkflowTestScopeEfModule.SchemaFamily, typeof(WorkflowTestScopeEntity), nameof(WorkflowTestScopeEntity.ContentJson))]

[assembly: EfSchemaFamily(UserTasksEfModule.SchemaFamily, "Workflows.Runtime", UserTasksEfModule.SchemaVersion, Entities = [typeof(UserTaskEntity), typeof(UserTaskFormEntity)])]
[assembly: EfSchemaContent(UserTasksEfModule.SchemaFamily, typeof(UserTaskEntity), nameof(UserTaskEntity.ContentJson))]
[assembly: EfSchemaContent(UserTasksEfModule.SchemaFamily, typeof(UserTaskFormEntity), nameof(UserTaskFormEntity.ContentJson))]

[assembly: EfSchemaFamily(StandaloneTriggersEfModule.SchemaFamily, "Workflows.Runtime", StandaloneTriggersEfModule.SemanticReservationsSchemaVersion,
    Entities = [typeof(StandaloneTriggerEntity), typeof(TriggerSubscriptionEntity), typeof(TriggerMutationEntity), typeof(RuntimeIngressReservationEntity)], Upcasters = [typeof(IngressOwnershipV1Upcaster)])]
[assembly: EfSchemaContent(StandaloneTriggersEfModule.SchemaFamily, typeof(StandaloneTriggerEntity), nameof(StandaloneTriggerEntity.ContentJson))]
[assembly: EfSchemaContent(StandaloneTriggersEfModule.SchemaFamily, typeof(TriggerSubscriptionEntity), nameof(TriggerSubscriptionEntity.ContentJson))]
[assembly: EfSchemaContent(StandaloneTriggersEfModule.SchemaFamily, typeof(TriggerMutationEntity), nameof(TriggerMutationEntity.ContentJson))]
[assembly: EfSchemaContent(StandaloneTriggersEfModule.SchemaFamily, typeof(RuntimeIngressReservationEntity), nameof(RuntimeIngressReservationEntity.ContentJson))]

[assembly: EfSchemaFamily(RuntimeKernelScheduleOccurrenceEfModule.SchemaFamily, "Workflows.Runtime", RuntimeKernelScheduleOccurrenceEfModule.SchemaVersion,
    Entities = [typeof(RuntimeKernelScheduleOccurrenceEntity)],
    Upcasters = [typeof(RuntimeKernelScheduleOccurrenceV1Upcaster), typeof(RuntimeKernelScheduleOccurrenceRetirementUpcaster), typeof(RuntimeKernelScheduleOccurrenceRenewalUpcaster)])]
[assembly: EfSchemaContent(RuntimeKernelScheduleOccurrenceEfModule.SchemaFamily, typeof(RuntimeKernelScheduleOccurrenceEntity),
    nameof(RuntimeKernelScheduleOccurrenceEntity.ContentJson))]
[assembly: EfSchemaFamily(RuntimeKernelScheduleControlEfModule.SchemaFamily, "Workflows.Runtime", RuntimeKernelScheduleControlEfModule.SchemaVersion,
    Entities = [typeof(RuntimeKernelScheduleControlEntity), typeof(RuntimeKernelScheduleControlScanEntity), typeof(RuntimeKernelScheduleCutoverEntity)],
    Upcasters = [typeof(RuntimeKernelScheduleControlV1Upcaster)])]
[assembly: EfSchemaContent(RuntimeKernelScheduleControlEfModule.SchemaFamily, typeof(RuntimeKernelScheduleControlEntity),
    nameof(RuntimeKernelScheduleControlEntity.ContentJson))]
[assembly: EfSchemaFamily(RuntimeKernelExecutablePinEfModule.SchemaFamily, "Workflows.Runtime", RuntimeKernelExecutablePinEfModule.SchemaVersion,
    Entities = [typeof(RuntimeKernelExecutablePinEntity), typeof(RuntimeKernelExecutablePinScanEntity)])]
[assembly: EfSchemaContent(RuntimeKernelExecutablePinEfModule.SchemaFamily, typeof(RuntimeKernelExecutablePinEntity),
    nameof(RuntimeKernelExecutablePinEntity.ContentJson))]
[assembly: EfSchemaFamily(RuntimeKernelExecutableProtectionEfModule.SchemaFamily, "Workflows.Runtime", RuntimeKernelExecutableProtectionEfModule.SchemaVersion,
    Entities = [typeof(RuntimeKernelExecutableProtectionEntity)])]

[assembly: EfSchemaFamily(RuntimeKernelEventPublicationEfModule.SchemaFamily, "Workflows.Runtime", RuntimeKernelEventPublicationEfModule.SchemaVersion,
    Entities = [typeof(RuntimeKernelEventPublicationEntity)])]
[assembly: EfSchemaFamily(RuntimeRegisteredWaitAcknowledgmentEfModule.SchemaFamily, "Workflows.Runtime", RuntimeRegisteredWaitAcknowledgmentEfModule.SchemaVersion,
    Entities = [typeof(RegisteredWaitAcknowledgmentEntity)])]
[assembly: EfSchemaContent(RuntimeKernelEventPublicationEfModule.SchemaFamily, typeof(RuntimeKernelEventPublicationEntity),
    nameof(RuntimeKernelEventPublicationEntity.ContentJson))]

[assembly: EfSchemaFamily(RuntimeAuthoredEventCohortEfModule.SchemaFamily, "Workflows.Runtime", RuntimeAuthoredEventCohortEfModule.SchemaVersion,
    Entities = [typeof(RuntimeAuthoredEventCohortEntity)])]
[assembly: EfSchemaContent(RuntimeAuthoredEventCohortEfModule.SchemaFamily, typeof(RuntimeAuthoredEventCohortEntity),
    nameof(RuntimeAuthoredEventCohortEntity.ContentJson))]
