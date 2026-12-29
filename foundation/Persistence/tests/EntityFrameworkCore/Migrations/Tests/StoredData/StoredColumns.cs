using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Expressions;
using Elsa.Serialization.Core;
using Elsa.Serialization.SystemText;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Persistence.EntityFrameworkCore.Migrations.Tests.StoredData;

/// <summary>What a column holds: documents, or a reason why there is no contract to record.</summary>
internal sealed record StoredColumn(JsonSerializerOptions Options, IReadOnlyList<StoredDocument> Documents, string? NoContract = null);

/// <summary>
/// Which documents the columns hold that a schema family declares as content, with the options their store serializes with.
/// A column whose property already has the type of its document is not listed: the model says what it holds.
/// </summary>
internal static class StoredColumns
{
    /// <summary>Every module keeps this table under its own name, with the same documents in it.</summary>
    public const string FinalizationTable = "__ElsaSchemaFinalization_";

    private static readonly JsonSerializerOptions Baseline = JsonBaseline.Options;
    private static readonly JsonSerializerOptions RuntimeArtifacts = StoredDocument.StaticMember<JsonSerializerOptions>("RuntimeArtifactJson.Options");
    private static readonly JsonSerializerOptions Finalization = StoredDocument.StaticMember<JsonSerializerOptions>("EfSchemaFinalizationStore.JsonOptions");
    private static readonly JsonSerializerOptions Payload = CreatePayloadOptions();

    /// <summary>The options of the only module whose properties have the type of their document.</summary>
    public static readonly JsonSerializerOptions TypedProperties = StoredDocument.StaticMember<JsonSerializerOptions>("ActivitiesDesignDbContext.Json");

    public static readonly IReadOnlyDictionary<string, StoredColumn> All = new Dictionary<string, StoredColumn>
    {
        [$"{FinalizationTable}*.IntentJson"] = Json(Finalization, "SchemaFinalizationIntent"),
        [$"{FinalizationTable}*.HoldsJson"] = Json(Finalization, "SchemaFinalizationHold[]"),
        [$"{FinalizationTable}*.HistoryJson"] = Json(Finalization, "SchemaFinalizationHistoryEntry[]"),
        [$"{FinalizationTable}*.FinishJson"] = Json(Finalization, "SchemaFinishRecord"),
        [$"{FinalizationTable}*.FinishHistoryJson"] = Json(Finalization, "SchemaFinishHistoryEntry[]"),

        ["elsa_ai_sessions.Payload"] = Assistant("AssistantSession"),
        ["elsa_ai_sessions.PausedTurnPayload"] = Assistant("AssistantPausedTurnRecord"),
        ["elsa_ai_sessions.PendingAuditsPayload"] = Assistant("AssistantAuditEvent[]"),
        ["elsa_ai_messages.Payload"] = Assistant("AssistantMessageRecord"),
        ["elsa_ai_context.Payload"] = Assistant("AssistantContextAttachment"),
        ["elsa_ai_proposals.Payload"] = Assistant("AssistantProposalRecord"),
        ["elsa_ai_audit.Payload"] = Assistant("AssistantAuditEvent"),

        ["elsa_agent_sources_copies.Content"] = Json("EfAgentSources.Json", "AgentSourceContent"),
        ["elsa_agent_sources_snapshots.Content"] = Json("EfAgentSources.Json", "AgentSourceContent"),

        ["elsa_activity_management_definitions.ContentAuthority"] = Json(TypedProperties, typeof(ActivityContentAuthority)),
        ["elsa_activity_definition_versions_v2.DescriptorPayloadSource"] = None("The descriptor of an activity is defined by the provider that made it."),
        ["elsa_activity_definition_versions_v2.DesignFacetsSource"] = Json("EfActivityDesignStores.Json", typeof(ActivityDesignFacet[])),
        ["elsa_activity_definition_versions_v2.InputsSource"] = Json("EfActivityDesignStores.Json", typeof(InputDefinition[])),
        ["elsa_activity_definition_versions_v2.OutputsSource"] = Json("EfActivityDesignStores.Json", typeof(OutputDefinition[])),
        ["elsa_activity_fork_receipts.DefinitionMaterialJson"] = Json("EfActivityDesignStores.Json", typeof(ActivityDefinition)),
        ["elsa_activity_design_operations.MutatedUnitsJson"] = Json("EfDesignAtomicWrite.Json", typeof(string[])),
        ["elsa_activity_design_operations.AuthoritativeResultJson"] = Json(Baseline,
            ("definition created", "ActivityDefinitionCreated"), ("version added", "ActivityDefinitionVersionAdded"), ("accepted", typeof(string))),
        ["elsa_activity_upgrade_plans.PlanJson"] = Json("EfActivityUpgradePlanStore.Json", "ActivityUpgradePlan"),
        ["elsa_activity_upgrade_apply_receipts.ReceiptJson"] = Json("EfActivityUpgradePlanStore.Json", "ActivityUpgradeApplyReceipt"),

        ["elsa_cluster_members.ReportJson"] = Json("MemberReportJson.Options", "MemberReportJson+ReportDocument"),
        ["elsa_connections.Payload"] = Json("EfConnectionRepository.Json", "ConnectionDocument"),
        ["elsa_studio_dashboard_resources.DocumentJson"] = Json("EfDashboardResourceStore.Json", "DashboardResourceDocument"),
        ["elsa_studio_preferences.ValueJson"] = None("Studio chooses what it keeps here."),
        ["elsa_data_protection_keys.Xml"] = None("ASP.NET Core writes and reads this XML."),
        ["elsa_secrets.Payload"] = Json("SecretsEfJson.Options", "Secret"),
        ["elsa_decisions.Json"] = Json("EfDecisionStore.Json",
            ("asset", "DecisionAsset"), ("version", "DecisionVersion"), ("case", "DecisionCase"), ("run", "DecisionTestReceipt"), ("operation", "DecisionOperationReceipt")),

        ["elsa_otel_resources.PayloadJson"] = Telemetry("TelemetryResource"),
        ["elsa_otel_traces.PayloadJson"] = Telemetry("TelemetryTrace"),
        ["elsa_otel_trace_summaries.PayloadJson"] = Telemetry("TelemetryTrace"),
        ["elsa_otel_trace_summaries.ServiceMembershipJson"] = Telemetry(typeof(string[])),
        ["elsa_otel_trace_summaries.WorkflowMembershipJson"] = Telemetry(typeof(string[])),
        ["elsa_otel_spans.PayloadJson"] = Telemetry("TelemetrySpan"),
        ["elsa_otel_instruments.PayloadJson"] = Telemetry("MetricInstrument"),
        ["elsa_otel_metric_points.PayloadJson"] = Telemetry("MetricPoint"),
        ["elsa_otel_logs.PayloadJson"] = Telemetry("OtlpLogRecord"),
        ["elsa_structured_log_records.PayloadJson"] = Json("EfStructuredLogStore.SerializerOptions", "StructuredLogEntry"),
        ["elsa_structured_log_append_operations.OutcomeJson"] = Json("EfStructuredLogStore.SerializerOptions", "EfStructuredLogStore+PersistedOutcome[]"),

        ["identity_applications.AllowedGrantTypesJson"] = Names(),
        ["identity_applications.ScopesJson"] = Names(),
        ["identity_claim_mappings.GrantPermissionsJson"] = Names(),
        ["identity_claim_mappings.GrantRolesJson"] = Names(),
        ["identity_roles.ClaimIdsJson"] = Names(),
        ["identity_roles.PermissionsJson"] = Names(),
        ["identity_roles.UserLinkIdsJson"] = Names(),
        ["identity_tenant_memberships.DirectPermissionsJson"] = Names(),
        ["identity_tenant_memberships.RoleIdsJson"] = Names(),
        ["identity_users.ClaimIdsJson"] = Names(),
        ["identity_users.DirectPermissionsJson"] = Names(),
        ["identity_users.LoginIdsJson"] = Names(),
        ["identity_users.RoleIdsJson"] = Names(),
        ["identity_users.RoleLinkIdsJson"] = Names(),
        ["identity_users.TenantMembershipIdsJson"] = Names(),
        ["identity_users.TokenIdsJson"] = Names(),
        // The two settings that hold a document of their own are below, with the settings themselves.
        ["identity_provider_configurations.SettingsJson"] = Settings(),
        ["identity_global_provider_configurations.SettingsJson"] = Settings(),
        ["identity_authentication_sessions.ProtectedPayload"] = Json("EfAuthenticationSessionStore.RetainedJson", "AuthenticationSessionRecord"),
        ["identity_authentication_artifacts.ProtectedPayload"] = Json("ExternalAuthenticationFlowService.RetainedJson",
            ("flow", "ExternalAuthenticationFlowService+FlowState"), ("preview", "ExternalAuthenticationFlowService+PreviewState")),

        ["elsa_workflow_sources_copies.Content"] = Json(Payload, "WorkflowDefinitionState"),
        ["elsa_workflow_sources_snapshots.Content"] = Json(Payload, "WorkflowDefinitionState"),
        ["elsa_workflow_definition_versions.StateSource"] = Json(Payload, "WorkflowDefinitionState"),
        ["elsa_workflow_templates.ContentJson"] = Json(Payload, "WorkflowTemplateContent"),
        ["elsa_workflow_definition_draft_layouts.RecordsJson"] = Json(Baseline, "DesignMetadataRecord[]"),
        ["elsa_workflow_definition_draft_layouts.ActivityPresentationJson"] = Json(Baseline, "ActivityPresentationRecord[]"),
        ["elsa_workflow_definition_version_layouts.RecordsJson"] = Json(Baseline, "DesignMetadataRecord[]"),
        ["elsa_workflow_definition_version_layouts.ActivityPresentationJson"] = Json(Baseline, "ActivityPresentationRecord[]"),
        ["elsa_design_operations.ResultJson"] = Json(Baseline,
            ("definition created", "WorkflowDefinitionCreated"), ("definition submitted", "SubmittedWorkflowDefinition"),
            ("version added", "WorkflowDefinitionVersionAdded"), ("template", "WorkflowTemplate"), ("organization", "WorkflowOrganization"),
            ("folder", "WorkflowFolder"), ("tag", "WorkflowTag"), ("view", "WorkflowLibraryView"), ("id", typeof(string)), ("done", typeof(bool))),
        ["elsa_workflow_library_audit.BeforeJson"] = None("Nothing reads it back, and each operation writes what it changed."),
        ["elsa_workflow_library_audit.AfterJson"] = None("Nothing reads it back, and each operation writes what it changed."),
        ["elsa_workflow_library_views.ContentJson"] = Json("EfWorkflowLibraryStore.Json", "EfWorkflowLibraryStore+ViewContent"),
        ["elsa_workflow_tags.ValuesJson"] = Json("EfWorkflowLibraryStore.Json", "WorkflowTagValue[]"),

        ["elsa_activity_draft_test_runs.Content"] = Json("PublishingEfJson.Options", "ActivityDraftTestRunReceipt"),
        ["elsa_activity_publication_receipts.Content"] = Json("PublishingEfJson.Options", "ActivityPublicationReceipt"),

        ["elsa_runtime_workflow_activation_slot.ContentJson"] = Runtime("WorkflowActivationSlot"),
        ["elsa_runtime_workflow_executable.ContentJson"] = Runtime(
            ("executable", "WorkflowExecutable"), ("model material", "EfWorkflowExecutableStore+ModelMaterialDocument")),
        ["elsa_runtime_workflow_executable_coordination.ContentJson"] = Runtime("EfWorkflowExecutableStore+CoordinationState"),
        // These two stores write an envelope by hand around the document.
        ["elsa_runtime_executable_activity_template.ContentJson"] = Runtime(("template", "ExecutableActivityTemplate")),
        ["elsa_runtime_workflow_executable_source_reference.ContentJson"] = Runtime(("reference", "WorkflowExecutableSourceReference")),
        ["elsa_runtime_executable_activity_template_hash_claim.ContentJson"] = Runtime("EfExecutableActivityTemplateStore+HashClaim"),
        ["elsa_runtime_executable_pin.ContentJson"] = Runtime("RuntimeExecutablePin"),
        ["elsa_runtime_workflow_trigger_binding.ContentJson"] = Runtime("WorkflowTriggerBinding"),
        ["elsa_runtime_trigger_binding_projection_state.ContentJson"] = None("A fingerprint, not a document."),
        ["elsa_runtime_workflow_test_scope.ContentJson"] = Runtime("WorkflowTestScopeRecord"),
        ["elsa_runtime_post_commit_outbox.ContentJson"] = Runtime("RuntimePostCommitOutboxItem"),
        ["elsa_runtime_event_publication.ContentJson"] = Runtime("RuntimeEventPublication"),
        ["elsa_runtime_schedule_control.ContentJson"] = Runtime("RuntimeScheduleControl"),
        ["elsa_runtime_schedule_occurrence.ContentJson"] = Runtime(
            ("occurrence", "RuntimeScheduleOccurrence"), ("renewed", "EfRuntimeScheduleOccurrenceStore+RenewedAcceptance"),
            ("retired", "EfRuntimeScheduleOccurrenceStore+RetiredOccurrence")),
        ["elsa_runtime_recurring_trigger_schedule.ContentJson"] = Runtime("RecurringTriggerSchedule"),
        ["elsa_runtime_recurring_schedule_projection_state.ContentJson"] =
            Json("EfRecurringTriggerScheduleStore.JsonOptions", "EfRecurringTriggerScheduleStore+ProjectionStateContent"),
        ["elsa_runtime_recurring_schedule_projection_state.ScheduleIdsJson"] = Json("EfRecurringTriggerScheduleStore.JsonOptions", typeof(string[])),
        ["elsa_runtime_recurring_schedule_projection_state.ScheduleFingerprintsJson"] =
            Json("EfRecurringTriggerScheduleStore.JsonOptions", typeof(Dictionary<string, string>)),
        ["elsa_runtime_ingress_reservation.ContentJson"] = Json("EfIngressReservationStore.Json", "RuntimeIngressReservation"),
        ["elsa_runtime_authored_event_cohort.ContentJson"] = Json(JsonSerializerOptions.Default, "EfRuntimeIngressDeliveryStore+AuthoredEventReceipt"),
        ["elsa_runtime_standalone_trigger.ContentJson"] = Json("EfStandaloneTriggerStore.JsonOptions", "StandaloneTrigger"),
        ["elsa_runtime_trigger_subscription.ContentJson"] = Json("EfStandaloneTriggerStore.JsonOptions", "EfStandaloneTriggerStore+SubscriptionJournal"),
        ["elsa_runtime_trigger_mutation.ContentJson"] = Json("EfStandaloneTriggerStore.JsonOptions", "TriggerMutationReceipt"),
        ["elsa_runtime_user_task.ContentJson"] = Json(Baseline, "UserTaskRecord"),
        ["elsa_runtime_user_task_form.ContentJson"] = Json(Baseline, ("version", "UserTaskFormVersion"), ("draft", "UserTaskFormDraft")),

        ["elsa3_reusable_import_collections.ContentJson"] = Json("Elsa3ImportRecordCodec.Json", "Elsa3ImportRecordCodec+CollectionDocument"),
        ["elsa3_reusable_import_receipts.ContentJson"] = Json("Elsa3ImportRecordCodec.Json", "Elsa3ImportRecordCodec+ReceiptDocument")
    };

    private static StoredColumn Json(JsonSerializerOptions options, params StoredDocument[] documents) => new(options, documents);
    private static StoredColumn Json(string options, params StoredDocument[] documents) => new(StoredDocument.StaticMember<JsonSerializerOptions>(options), documents);
    private static StoredColumn Runtime(params StoredDocument[] documents) => new(RuntimeArtifacts, documents);
    private static StoredColumn Telemetry(StoredDocument document) => Json("EfOpenTelemetryStore.SerializerOptions", document);
    private static StoredColumn None(string reason) => new(Baseline, [], reason);

    /// <summary>Encrypted, inside an envelope that every assistant record shares.</summary>
    private static StoredColumn Assistant(string document) =>
        Json("AssistantRecordCodec.ValueOptions", ("value", document), ("envelope", "AssistantRecordCodec+Envelope"));

    private static StoredColumn Names() => Json(JsonSerializerOptions.Default, typeof(string[]));

    private static StoredColumn Settings() => Json("ProviderConnectionCatalog.RetainedJson",
        ("settings", typeof(string[][])), ("connections", "Elsa.Foundation.Identity.ExternalAuthentication.Core.ConnectionRecord[]"), ("connection proofs", "ConnectionProofStore+Envelope"));

    /// <summary>The options of <see cref="IPayloadSerializer"/> once a host has started.</summary>
    private static JsonSerializerOptions CreatePayloadOptions()
    {
        var services = new ServiceCollection().AddLogging();
        new SerializationFeature().ConfigureServices(services);
        new ExpressionsFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        var options = new JsonSerializerOptions(provider.GetRequiredService<IPayloadSerializer>().GetOptions());
        foreach (var converter in provider.GetServices<IJsonConverterSource>().SelectMany(source => source.GetConverters()))
            options.Converters.Add(converter);
        return options;
    }
}
