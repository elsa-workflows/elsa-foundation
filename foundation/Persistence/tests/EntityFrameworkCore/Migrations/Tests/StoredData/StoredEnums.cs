using Elsa.Secrets.Core;
using Elsa.Secrets.Persistence.EntityFrameworkCore.Stores;
using Microsoft.Extensions.Logging;

namespace Elsa.Persistence.EntityFrameworkCore.Migrations.Tests.StoredData;

/// <summary>
/// The columns in which a store keeps an enum value as a plain number or text. The model says nothing about these, so this
/// list is kept by hand. A column whose property has the type of the enum is not listed.
/// </summary>
internal static class StoredEnums
{
    public static readonly IReadOnlyDictionary<string, Type> Numbers = Types(
        ("identity_users.Status", "UserStatus"),
        ("identity_users.Ownership", "ResourceOwnership"),
        ("identity_tenant_memberships.Status", "TenantMembershipStatus"),
        ("identity_credentials.Kind", "CredentialKind"),
        ("identity_credentials.Status", "CredentialStatus"),
        ("identity_credentials.SubjectType", "CredentialSubjectType"),
        ("identity_external_logins.LinkPolicy", "ExternalIdentityLinkPolicy"),
        ("identity_mutation_receipts.Status", "EfIdentityWriteStatus"),
        ("identity_authentication_artifacts.Purpose", "AuthenticationArtifactPurpose"),
        ("identity_provider_configurations.PermissionPropagation", "PermissionPropagationMode"),
        ("identity_global_provider_configurations.PermissionPropagation", "PermissionPropagationMode"),
        ("elsa_ai_audit.Kind", "AssistantAuditEventKind"),
        ("elsa_ai_messages.Role", "AssistantMessageRole"),
        ("elsa_ai_messages.Status", "AssistantMessageStatus"),
        ("elsa_ai_proposals.Status", "AssistantActionProposalStatus"),
        ("elsa_ai_sessions.Status", "AssistantSessionStatus"),
        ("elsa_otel_resources.Status", "TelemetryResourceStatus"),
        ("elsa_otel_spans.Status", "SpanStatus"),
        ("elsa_otel_traces.Status", "SpanStatus"),
        ("elsa_otel_trace_summaries.Status", "SpanStatus"),
        ("elsa_structured_log_records.Level", typeof(LogLevel)),
        ("elsa_runtime_post_commit_outbox.Status", "RuntimePostCommitOutboxStatus"),
        ("elsa_runtime_recurring_trigger_schedule.Kind", "RecurringScheduleKind"),
        ("elsa_runtime_standalone_trigger.DesiredState", "TriggerDesiredState"),
        ("elsa_runtime_user_task.Status", "UserTaskStatus"),
        ("elsa_runtime_workflow_test_scope.State", "WorkflowTestScopeState"),
        ("elsa_runtime_workflow_trigger_binding.Cardinality", "TriggerCardinality"));

    public static readonly IReadOnlyDictionary<string, string[]> Names = Types(
        ("elsa_cluster_members.Status", "MemberStatus"),
        ("elsa_runtime_workflow_executable_source_reference.Scope", "WorkflowExecutableReferenceScope"),
        ("elsa_activity_draft_test_runs.Status", "ActivityDraftTestRunReceiptStatus"),
        ("elsa_activity_publication_receipts.Status", "ActivityPublicationReceiptStatus"),
        ("elsa_publication_policies.DefaultAction", "PublicationPolicyDefaultAction"),
        ("elsa_publication_records.Status", "Elsa.Workflows.Publishing.Core.Models.PublicationStatus"),
        ("elsa_publication_snapshot_reviews.Action", "PublicationAction"),
        ("elsa_publication_snapshot_reviews.RequestedAction", "PublicationAction"),
        ("elsa_publication_snapshot_reviews.PolicySource", "PublicationPolicySource"))
        .ToDictionary(column => column.Key, column => Enum.GetNames(column.Value))
        .Append(new("elsa_secrets.Status", [.. Enum.GetValues<SecretStatus>().Select(SecretsSearchKeys.StatusValue)]))
        .ToDictionary();

    private static Dictionary<string, Type> Types(params (string Column, StoredDocument Enum)[] columns) =>
        columns.ToDictionary(column => column.Column, column => column.Enum.Type);
}
