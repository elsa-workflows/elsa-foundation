using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Migrations.Runtime.PostgreSql
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "__ElsaDatabaseIdentity_ElsaRuntime",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    DatabaseIdentity = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK___ElsaDatabaseIdentity_ElsaRuntime", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "__ElsaSchemaFinalization_ElsaRuntime",
                columns: table => new
                {
                    Family = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    DatabaseIdentity = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    FinalizedVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    IntentJson = table.Column<string>(type: "text", nullable: true),
                    HoldsJson = table.Column<string>(type: "text", nullable: false),
                    HistoryJson = table.Column<string>(type: "text", nullable: false),
                    FinishJson = table.Column<string>(type: "text", nullable: true),
                    FinishHistoryJson = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK___ElsaSchemaFinalization_ElsaRuntime", x => x.Family);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_authored_event_cohort",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SourceFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ContentJson = table.Column<string>(type: "text", nullable: false),
                    AcceptedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, defaultValue: "1.0.0")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_authored_event_cohort", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_event_publication",
                columns: table => new
                {
                    SlotHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    ScopeHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TenantHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    InsertionOrdinal = table.Column<long>(type: "bigint", nullable: true),
                    ArtifactId = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    ContentJson = table.Column<string>(type: "text", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Current = table.Column<bool>(type: "boolean", nullable: false),
                    Applied = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_event_publication", x => new { x.ScopeHash, x.SlotHash, x.Revision });
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_executable_activity_template",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ScopeKey = table.Column<string>(type: "text", nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TemplateId = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    TemplateIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TemplateHash = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    TemplateHashHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TemplateIdOrderKey = table.Column<string>(type: "character varying(655)", maxLength: 655, nullable: false),
                    ContentJson = table.Column<string>(type: "text", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    IncarnationId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_executable_activity_template", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_executable_activity_template_hash_claim",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ScopeKey = table.Column<string>(type: "text", nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TemplateHash = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    TemplateHashHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TemplateId = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    ContentJson = table.Column<string>(type: "text", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    IncarnationId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_executable_activity_template_hash_claim", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_executable_pin",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ScopeKey = table.Column<string>(type: "text", nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ArtifactId = table.Column<string>(type: "text", nullable: false),
                    ArtifactIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ContentJson = table.Column<string>(type: "text", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    InsertionOrdinal = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_executable_pin", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_executable_pin_scan",
                columns: table => new
                {
                    ScopeKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ScopeKey = table.Column<string>(type: "text", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    LastOrdinal = table.Column<long>(type: "bigint", nullable: false),
                    Pass = table.Column<Guid>(type: "uuid", nullable: false),
                    Through = table.Column<long>(type: "bigint", nullable: true),
                    AfterOrdinal = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_executable_pin_scan", x => x.ScopeKeyHash);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_executable_protection",
                columns: table => new
                {
                    ScopeKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ArtifactIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ScopeKey = table.Column<string>(type: "text", nullable: false),
                    ArtifactId = table.Column<string>(type: "text", nullable: false),
                    ActivatedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    SupersededAtUtcTicks = table.Column<long>(type: "bigint", nullable: true),
                    ReleasedAtUtcTicks = table.Column<long>(type: "bigint", nullable: true),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_executable_protection", x => new { x.ScopeKeyHash, x.ArtifactIdHash });
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_ingress_reservation",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    ScopeKey = table.Column<string>(type: "text", nullable: false),
                    ScopeHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TenantKey = table.Column<string>(type: "text", nullable: false),
                    StimulusType = table.Column<string>(type: "text", nullable: false),
                    StimulusTypeHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    StimulusHash = table.Column<string>(type: "text", nullable: false),
                    StimulusHashHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    OwnerKind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    OwnerId = table.Column<string>(type: "text", nullable: false),
                    OwnerHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    ContentJson = table.Column<string>(type: "text", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_ingress_reservation", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_post_commit_outbox",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    ScopeKey = table.Column<string>(type: "text", maxLength: 684, nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    OutboxItemId = table.Column<string>(type: "text", nullable: false),
                    OutboxItemIdOrderKey = table.Column<string>(type: "text", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    RecordedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    ClaimableAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    ClaimableIsEligible = table.Column<bool>(type: "boolean", nullable: false),
                    ContentJson = table.Column<string>(type: "text", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_post_commit_outbox", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_recurring_schedule_projection_state",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(264)", maxLength: 264, nullable: false),
                    ScopeKey = table.Column<string>(type: "text", maxLength: 684, nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ActivationId = table.Column<string>(type: "character varying(344)", maxLength: 344, nullable: false),
                    ActivationIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ActivationIdOrderKey = table.Column<string>(type: "character varying(516)", maxLength: 516, nullable: false),
                    ArtifactId = table.Column<string>(type: "text", maxLength: 344, nullable: true),
                    ArtifactIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ArtifactIdOrderKey = table.Column<string>(type: "character varying(516)", maxLength: 516, nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    ScheduleCount = table.Column<int>(type: "integer", nullable: false),
                    ProjectionFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ScheduleIdsJson = table.Column<string>(type: "text", nullable: false),
                    ScheduleFingerprintsJson = table.Column<string>(type: "text", nullable: false),
                    ContentJson = table.Column<string>(type: "text", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_recurring_schedule_projection_state", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_recurring_trigger_schedule",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(264)", maxLength: 264, nullable: false),
                    ScopeKey = table.Column<string>(type: "text", maxLength: 684, nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ScheduleId = table.Column<string>(type: "character varying(4104)", maxLength: 4104, nullable: false),
                    ScheduleIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ScheduleIdOrderKey = table.Column<string>(type: "character varying(6160)", maxLength: 6160, nullable: false),
                    ArtifactId = table.Column<string>(type: "character varying(344)", maxLength: 344, nullable: true),
                    ArtifactIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ArtifactIdOrderKey = table.Column<string>(type: "character varying(516)", maxLength: 516, nullable: true),
                    ExecutableNodeId = table.Column<string>(type: "text", nullable: true),
                    StimulusType = table.Column<string>(type: "text", nullable: true),
                    StimulusHash = table.Column<string>(type: "text", nullable: true),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    Expression = table.Column<string>(type: "text", nullable: false),
                    NextOccurrenceUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    NextOccurrenceOffsetMinutes = table.Column<int>(type: "integer", nullable: false),
                    CreatedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAtOffsetMinutes = table.Column<int>(type: "integer", nullable: false),
                    ActivationId = table.Column<string>(type: "text", maxLength: 344, nullable: true),
                    ActivationIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ActivationIdOrderKey = table.Column<string>(type: "character varying(516)", maxLength: 516, nullable: true),
                    SlotId = table.Column<string>(type: "text", nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    ClaimOwnerId = table.Column<string>(type: "character varying(344)", maxLength: 344, nullable: true),
                    ClaimToken = table.Column<long>(type: "bigint", nullable: false),
                    ClaimedAtUtcTicks = table.Column<long>(type: "bigint", nullable: true),
                    ClaimedAtOffsetMinutes = table.Column<int>(type: "integer", nullable: true),
                    VisibleAfterUtcTicks = table.Column<long>(type: "bigint", nullable: true),
                    VisibleAfterOffsetMinutes = table.Column<int>(type: "integer", nullable: true),
                    FailureCount = table.Column<int>(type: "integer", nullable: false),
                    ContentJson = table.Column<string>(type: "text", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_recurring_trigger_schedule", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_registered_wait_ack",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    RunReference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_registered_wait_ack", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_schedule_control",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TenantKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    OwnerSlotHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ContentJson = table.Column<string>(type: "text", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    InsertionOrdinal = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_schedule_control", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_schedule_control_scan",
                columns: table => new
                {
                    ScopeKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TenantKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, defaultValue: "1.0.0"),
                    LastOrdinal = table.Column<long>(type: "bigint", nullable: false),
                    Pass = table.Column<long>(type: "bigint", nullable: false),
                    Through = table.Column<long>(type: "bigint", nullable: true),
                    AfterOrdinal = table.Column<long>(type: "bigint", nullable: false),
                    AfterId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_schedule_control_scan", x => new { x.ScopeKeyHash, x.TenantKeyHash });
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_schedule_cutover",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ActivatedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_schedule_cutover", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_schedule_occurrence",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ScopeKey = table.Column<string>(type: "text", nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TenantKey = table.Column<string>(type: "text", nullable: false),
                    TenantKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ArtifactId = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    ContentJson = table.Column<string>(type: "text", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    AcceptedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    ActorReference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    RetiredAtUtcTicks = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_schedule_occurrence", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_standalone_trigger",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ScopeKey = table.Column<string>(type: "text", nullable: false),
                    ScopeHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TenantKey = table.Column<string>(type: "text", nullable: false),
                    TenantHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TriggerKey = table.Column<string>(type: "text", nullable: false),
                    TriggerOrderKey = table.Column<string>(type: "character varying(516)", maxLength: 516, nullable: false),
                    TypeKey = table.Column<string>(type: "text", nullable: false),
                    TypeHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SearchName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    DesiredState = table.Column<int>(type: "integer", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    ContentJson = table.Column<string>(type: "text", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_standalone_trigger", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_trigger_binding_projection_state",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(264)", maxLength: 264, nullable: false),
                    ScopeKey = table.Column<string>(type: "text", maxLength: 684, nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ActivationId = table.Column<string>(type: "character varying(344)", maxLength: 344, nullable: false),
                    ActivationIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ActivationIdOrderKey = table.Column<string>(type: "character varying(516)", maxLength: 516, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    BindingCount = table.Column<int>(type: "integer", nullable: false),
                    ProjectionFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ContentJson = table.Column<string>(type: "text", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_trigger_binding_projection_state", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_trigger_mutation",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ScopeKey = table.Column<string>(type: "text", nullable: false),
                    TenantKey = table.Column<string>(type: "text", nullable: false),
                    ActorKey = table.Column<string>(type: "text", nullable: false),
                    RequestKey = table.Column<string>(type: "text", nullable: false),
                    TriggerRowId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ContentJson = table.Column<string>(type: "text", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_trigger_mutation", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_trigger_subscription",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ScopeKey = table.Column<string>(type: "text", nullable: false),
                    ScopeHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TenantKey = table.Column<string>(type: "text", nullable: false),
                    TenantHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TriggerRowId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SubscriptionKey = table.Column<string>(type: "text", nullable: false),
                    SubscriptionOrderKey = table.Column<string>(type: "character varying(516)", maxLength: 516, nullable: false),
                    DefinitionHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    DefinitionKey = table.Column<string>(type: "text", nullable: false),
                    SlotKey = table.Column<string>(type: "text", nullable: false),
                    SlotHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    ContentJson = table.Column<string>(type: "text", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_trigger_subscription", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_user_task",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ScopeKey = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    ScopeHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TenantHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TenantKey = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    TaskId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ExecutionHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    AssigneeHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    GroupHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ClaimantHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ExecutionKey = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: false),
                    AssigneeKey = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    GroupKey = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    ClaimantKey = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    SearchTitle = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    ContentJson = table.Column<string>(type: "text", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_user_task", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_user_task_form",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ScopeKey = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    ScopeHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TenantHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TenantKey = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    FormKey = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    VersionKey = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    ContentJson = table.Column<string>(type: "text", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_user_task_form", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_workflow_activation_slot",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(264)", maxLength: 264, nullable: false),
                    ScopeKey = table.Column<string>(type: "text", maxLength: 684, nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SlotId = table.Column<string>(type: "character varying(752)", maxLength: 752, nullable: false),
                    SlotIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SlotIdOrderKey = table.Column<string>(type: "character varying(1128)", maxLength: 1128, nullable: false),
                    WorkflowDefinitionId = table.Column<string>(type: "character varying(344)", maxLength: 344, nullable: false),
                    WorkflowDefinitionIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    WorkflowDefinitionIdOrderKey = table.Column<string>(type: "character varying(516)", maxLength: 516, nullable: false),
                    SlotName = table.Column<string>(type: "character varying(344)", maxLength: 344, nullable: false),
                    SlotNameHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SlotNameOrderKey = table.Column<string>(type: "character varying(516)", maxLength: 516, nullable: false),
                    ActiveActivationId = table.Column<string>(type: "text", maxLength: 344, nullable: true),
                    ActiveActivationIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ActiveActivationIdOrderKey = table.Column<string>(type: "character varying(516)", maxLength: 516, nullable: true),
                    ActiveActivationUniquenessKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UnpublishedArtifactIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    SourceKind = table.Column<string>(type: "text", maxLength: 344, nullable: true),
                    SourceId = table.Column<string>(type: "text", maxLength: 344, nullable: true),
                    UpdatedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAtOffsetMinutes = table.Column<int>(type: "integer", nullable: false),
                    ContentJson = table.Column<string>(type: "text", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_workflow_activation_slot", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_workflow_executable",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    IsModelMaterial = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    ScopeKey = table.Column<string>(type: "text", nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ArtifactId = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    ArtifactIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ArtifactHash = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    ArtifactIdOrderKey = table.Column<string>(type: "character varying(655)", maxLength: 655, nullable: false),
                    ContentJson = table.Column<string>(type: "text", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    IncarnationId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_workflow_executable", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_workflow_executable_coordination",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ScopeKey = table.Column<string>(type: "text", nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ArtifactId = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    ArtifactIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ContentJson = table.Column<string>(type: "text", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    SavedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    IncarnationId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_workflow_executable_coordination", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_workflow_executable_dependency",
                columns: table => new
                {
                    ScopeKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ParentArtifactIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ChildArtifactIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_workflow_executable_dependency", x => new { x.ScopeKeyHash, x.ParentArtifactIdHash, x.ChildArtifactIdHash });
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_workflow_executable_root_write_lease",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ScopeKey = table.Column<string>(type: "text", nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ArtifactId = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    ArtifactIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    LeaseId = table.Column<string>(type: "text", nullable: false),
                    Token = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ExpiresAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    IncarnationId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_workflow_executable_root_write_lease", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_workflow_executable_source_reference",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    SourceReferenceId = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    SourceReferenceIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SourceReferenceIdOrderKey = table.Column<string>(type: "character varying(655)", maxLength: 655, nullable: false),
                    ArtifactId = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    ArtifactIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    DefinitionVersionId = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    DefinitionVersionIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    DefinitionId = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    DefinitionIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ScopeKey = table.Column<string>(type: "text", nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ScopeKeyOrderKey = table.Column<string>(type: "text", nullable: false),
                    Scope = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    IsRetired = table.Column<bool>(type: "boolean", nullable: false),
                    ExpiresAtUtcTicks = table.Column<long>(type: "bigint", nullable: true),
                    ContentJson = table.Column<string>(type: "text", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    IncarnationId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_workflow_executable_source_reference", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_workflow_test_scope",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    AccessScopeKey = table.Column<string>(type: "character varying(684)", maxLength: 684, nullable: false),
                    AccessScopeKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ScopeId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    ScopeIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ScopeIdOrderKey = table.Column<string>(type: "character varying(516)", maxLength: 516, nullable: false),
                    TenantId = table.Column<string>(type: "character varying(684)", maxLength: 684, nullable: true),
                    TenantIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Partition = table.Column<string>(type: "character varying(684)", maxLength: 684, nullable: false),
                    PartitionHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    PartitionOrderKey = table.Column<string>(type: "character varying(516)", maxLength: 516, nullable: false),
                    ExpiresAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    State = table.Column<int>(type: "integer", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    ContentJson = table.Column<string>(type: "text", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_workflow_test_scope", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_workflow_trigger_binding",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(264)", maxLength: 264, nullable: false),
                    ScopeKey = table.Column<string>(type: "text", maxLength: 684, nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TriggerBindingId = table.Column<string>(type: "character varying(344)", maxLength: 344, nullable: false),
                    TriggerBindingIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TriggerBindingIdOrderKey = table.Column<string>(type: "character varying(516)", maxLength: 516, nullable: false),
                    ArtifactId = table.Column<string>(type: "character varying(344)", maxLength: 344, nullable: false),
                    ArtifactIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ArtifactIdOrderKey = table.Column<string>(type: "character varying(516)", maxLength: 516, nullable: false),
                    DefinitionId = table.Column<string>(type: "character varying(344)", maxLength: 344, nullable: false),
                    ArtifactVersion = table.Column<string>(type: "character varying(344)", maxLength: 344, nullable: false),
                    ArtifactHash = table.Column<string>(type: "character varying(344)", maxLength: 344, nullable: false),
                    ExecutableNodeId = table.Column<string>(type: "character varying(344)", maxLength: 344, nullable: false),
                    StimulusType = table.Column<string>(type: "character varying(640)", maxLength: 640, nullable: false),
                    StimulusHash = table.Column<string>(type: "character varying(344)", maxLength: 344, nullable: false),
                    StimulusLookupKey = table.Column<string>(type: "character varying(344)", maxLength: 344, nullable: false),
                    StimulusTypeLookupKey = table.Column<string>(type: "character varying(344)", maxLength: 344, nullable: false),
                    CorrelationScope = table.Column<string>(type: "text", maxLength: 344, nullable: true),
                    ActivationId = table.Column<string>(type: "text", maxLength: 344, nullable: true),
                    ActivationIdHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ActivationIdOrderKey = table.Column<string>(type: "character varying(516)", maxLength: 516, nullable: true),
                    SlotId = table.Column<string>(type: "text", maxLength: 344, nullable: true),
                    Cardinality = table.Column<int>(type: "integer", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAtOffsetMinutes = table.Column<int>(type: "integer", nullable: false),
                    ContentJson = table.Column<string>(type: "text", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_workflow_trigger_binding", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX___ElsaDatabaseIdentity_ElsaRuntime_SchemaVersion",
                table: "__ElsaDatabaseIdentity_ElsaRuntime",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX___ElsaSchemaFinalization_ElsaRuntime_SchemaVersion",
                table: "__ElsaSchemaFinalization_ElsaRuntime",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_authored_event_cohort_AcceptedAtUtcTicks",
                table: "elsa_runtime_authored_event_cohort",
                column: "AcceptedAtUtcTicks");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_authored_event_cohort_SchemaVersion",
                table: "elsa_runtime_authored_event_cohort",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_event_publication_SchemaVersion",
                table: "elsa_runtime_event_publication",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_event_publication_ScopeHash_SlotHash_Current",
                table: "elsa_runtime_event_publication",
                columns: new[] { "ScopeHash", "SlotHash", "Current" });

            migrationBuilder.CreateIndex(
                name: "IX_EventPublication_Apply",
                table: "elsa_runtime_event_publication",
                columns: new[] { "ScopeHash", "TenantHash", "Current", "Applied", "SlotHash", "Revision" });

            migrationBuilder.CreateIndex(
                name: "IX_EventPublication_ApplyLegacy",
                table: "elsa_runtime_event_publication",
                columns: new[] { "ScopeHash", "TenantHash", "InsertionOrdinal", "Current", "Applied", "SlotHash", "Revision" });

            migrationBuilder.CreateIndex(
                name: "IX_EventPublication_ApplyScan",
                table: "elsa_runtime_event_publication",
                columns: new[] { "ScopeHash", "TenantHash", "Current", "Applied", "InsertionOrdinal" });

            migrationBuilder.CreateIndex(
                name: "IX_EventPublication_Retain",
                table: "elsa_runtime_event_publication",
                columns: new[] { "ScopeHash", "TenantHash", "Current", "SlotHash", "Revision" });

            migrationBuilder.CreateIndex(
                name: "IX_EventPublication_RetainLegacy",
                table: "elsa_runtime_event_publication",
                columns: new[] { "ScopeHash", "TenantHash", "InsertionOrdinal", "Current", "SlotHash", "Revision" });

            migrationBuilder.CreateIndex(
                name: "IX_EventPublication_RetainScan",
                table: "elsa_runtime_event_publication",
                columns: new[] { "ScopeHash", "TenantHash", "Current", "InsertionOrdinal" });

            migrationBuilder.CreateIndex(
                name: "UX_EventPublication_InsertionOrdinal",
                table: "elsa_runtime_event_publication",
                columns: new[] { "ScopeHash", "TenantHash", "InsertionOrdinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_executable_activity_template_SchemaVersion",
                table: "elsa_runtime_executable_activity_template",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_executable_activity_template_ScopeKeyHash_Tem~1",
                table: "elsa_runtime_executable_activity_template",
                columns: new[] { "ScopeKeyHash", "TemplateIdHash", "TemplateId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_executable_activity_template_ScopeKeyHash_Temp~",
                table: "elsa_runtime_executable_activity_template",
                columns: new[] { "ScopeKeyHash", "TemplateHashHash", "TemplateHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_executable_activity_template_hash_claim_Schema~",
                table: "elsa_runtime_executable_activity_template_hash_claim",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_executable_activity_template_hash_claim_ScopeK~",
                table: "elsa_runtime_executable_activity_template_hash_claim",
                columns: new[] { "ScopeKeyHash", "TemplateHashHash", "TemplateHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_executable_pin_SchemaVersion",
                table: "elsa_runtime_executable_pin",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_ExecutablePin_Artifact",
                table: "elsa_runtime_executable_pin",
                columns: new[] { "ScopeKeyHash", "ArtifactIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_ExecutablePin_Open",
                table: "elsa_runtime_executable_pin",
                columns: new[] { "ScopeKeyHash", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_ExecutablePin_Scan",
                table: "elsa_runtime_executable_pin",
                columns: new[] { "ScopeKeyHash", "InsertionOrdinal" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_executable_pin_scan_SchemaVersion",
                table: "elsa_runtime_executable_pin_scan",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_executable_protection_SchemaVersion",
                table: "elsa_runtime_executable_protection",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_ExecutableProtection_Unreleased",
                table: "elsa_runtime_executable_protection",
                columns: new[] { "ScopeKeyHash", "ReleasedAtUtcTicks" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_ingress_reservation_SchemaVersion",
                table: "elsa_runtime_ingress_reservation",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_ingress_reservation_ScopeHash_OwnerKind_OwnerH~",
                table: "elsa_runtime_ingress_reservation",
                columns: new[] { "ScopeHash", "OwnerKind", "OwnerHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_ingress_reservation_ScopeHash_StimulusTypeHash~",
                table: "elsa_runtime_ingress_reservation",
                columns: new[] { "ScopeHash", "StimulusTypeHash", "StimulusHashHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_post_commit_outbox_SchemaVersion",
                table: "elsa_runtime_post_commit_outbox",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_post_commit_outbox_ScopeKeyHash_ClaimableIsEli~",
                table: "elsa_runtime_post_commit_outbox",
                columns: new[] { "ScopeKeyHash", "ClaimableIsEligible", "ClaimableAtUtcTicks", "RecordedAtUtcTicks" });

            migrationBuilder.CreateIndex(
                name: "IX_PostCommitOutbox_Status",
                table: "elsa_runtime_post_commit_outbox",
                columns: new[] { "ScopeKeyHash", "Status", "RecordedAtUtcTicks" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_recurring_schedule_projection_state_SchemaVers~",
                table: "elsa_runtime_recurring_schedule_projection_state",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_recurring_schedule_projection_state_ScopeKeyH~1",
                table: "elsa_runtime_recurring_schedule_projection_state",
                columns: new[] { "ScopeKeyHash", "ArtifactIdHash", "ActivationIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_recurring_schedule_projection_state_ScopeKeyHa~",
                table: "elsa_runtime_recurring_schedule_projection_state",
                columns: new[] { "ScopeKeyHash", "ActivationIdHash", "ActivationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_recurring_trigger_schedule_SchemaVersion",
                table: "elsa_runtime_recurring_trigger_schedule",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_recurring_trigger_schedule_ScopeKeyHash_Activa~",
                table: "elsa_runtime_recurring_trigger_schedule",
                columns: new[] { "ScopeKeyHash", "ActivationIdHash", "ScheduleIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_recurring_trigger_schedule_ScopeKeyHash_Artifa~",
                table: "elsa_runtime_recurring_trigger_schedule",
                columns: new[] { "ScopeKeyHash", "ArtifactIdHash", "ScheduleIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_recurring_trigger_schedule_ScopeKeyHash_IsActi~",
                table: "elsa_runtime_recurring_trigger_schedule",
                columns: new[] { "ScopeKeyHash", "IsActive", "NextOccurrenceUtcTicks", "ScheduleIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_recurring_trigger_schedule_ScopeKeyHash_Schedu~",
                table: "elsa_runtime_recurring_trigger_schedule",
                columns: new[] { "ScopeKeyHash", "ScheduleIdHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_registered_wait_ack_SchemaVersion",
                table: "elsa_runtime_registered_wait_ack",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_registered_wait_ack_Tenant_Id",
                table: "elsa_runtime_registered_wait_ack",
                columns: new[] { "Tenant", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_registered_wait_ack_Tenant_RunReference",
                table: "elsa_runtime_registered_wait_ack",
                columns: new[] { "Tenant", "RunReference" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_schedule_control_SchemaVersion",
                table: "elsa_runtime_schedule_control",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleControl_Owner",
                table: "elsa_runtime_schedule_control",
                columns: new[] { "ScopeKeyHash", "OwnerSlotHash" });

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleControl_Scan",
                table: "elsa_runtime_schedule_control",
                columns: new[] { "ScopeKeyHash", "TenantKeyHash", "InsertionOrdinal", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleControl_Tenant",
                table: "elsa_runtime_schedule_control",
                columns: new[] { "ScopeKeyHash", "TenantKeyHash", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_schedule_control_scan_SchemaVersion",
                table: "elsa_runtime_schedule_control_scan",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_schedule_cutover_SchemaVersion",
                table: "elsa_runtime_schedule_cutover",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_schedule_occurrence_SchemaVersion",
                table: "elsa_runtime_schedule_occurrence",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleOccurrence_ArtifactPin",
                table: "elsa_runtime_schedule_occurrence",
                columns: new[] { "ScopeKeyHash", "RetiredAtUtcTicks", "ArtifactId" });

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleOccurrence_Open",
                table: "elsa_runtime_schedule_occurrence",
                columns: new[] { "ScopeKeyHash", "TenantKeyHash", "RetiredAtUtcTicks", "AcceptedAtUtcTicks", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleOccurrence_Pending",
                table: "elsa_runtime_schedule_occurrence",
                columns: new[] { "ScopeKeyHash", "TenantKeyHash", "ActorReference", "AcceptedAtUtcTicks", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_standalone_trigger_SchemaVersion",
                table: "elsa_runtime_standalone_trigger",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_standalone_trigger_ScopeHash_TenantHash_Desire~",
                table: "elsa_runtime_standalone_trigger",
                columns: new[] { "ScopeHash", "TenantHash", "DesiredState", "TriggerOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_trigger_binding_projection_state_SchemaVersion",
                table: "elsa_runtime_trigger_binding_projection_state",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_trigger_binding_projection_state_ScopeKeyHash_~",
                table: "elsa_runtime_trigger_binding_projection_state",
                columns: new[] { "ScopeKeyHash", "ActivationIdHash", "ActivationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_trigger_mutation_SchemaVersion",
                table: "elsa_runtime_trigger_mutation",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_trigger_mutation_TriggerRowId",
                table: "elsa_runtime_trigger_mutation",
                column: "TriggerRowId");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_trigger_subscription_SchemaVersion",
                table: "elsa_runtime_trigger_subscription",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_trigger_subscription_ScopeHash_TenantHash_Defi~",
                table: "elsa_runtime_trigger_subscription",
                columns: new[] { "ScopeHash", "TenantHash", "DefinitionHash", "IsDeleted", "SubscriptionOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_trigger_subscription_TriggerRowId_IsDeleted",
                table: "elsa_runtime_trigger_subscription",
                columns: new[] { "TriggerRowId", "IsDeleted" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_user_task_SchemaVersion",
                table: "elsa_runtime_user_task",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_user_task_ScopeHash_AssigneeHash_Status_TaskId",
                table: "elsa_runtime_user_task",
                columns: new[] { "ScopeHash", "AssigneeHash", "Status", "TaskId" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_user_task_ScopeHash_ExecutionHash_Status",
                table: "elsa_runtime_user_task",
                columns: new[] { "ScopeHash", "ExecutionHash", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_user_task_ScopeHash_GroupHash_Status_TaskId",
                table: "elsa_runtime_user_task",
                columns: new[] { "ScopeHash", "GroupHash", "Status", "TaskId" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_user_task_ScopeHash_Status_TaskId",
                table: "elsa_runtime_user_task",
                columns: new[] { "ScopeHash", "Status", "TaskId" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_user_task_ScopeHash_TaskId",
                table: "elsa_runtime_user_task",
                columns: new[] { "ScopeHash", "TaskId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_user_task_form_SchemaVersion",
                table: "elsa_runtime_user_task_form",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_user_task_form_ScopeHash_TenantHash_Id",
                table: "elsa_runtime_user_task_form",
                columns: new[] { "ScopeHash", "TenantHash", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_ActivationSlot_Unpublished",
                table: "elsa_runtime_workflow_activation_slot",
                columns: new[] { "ScopeKeyHash", "UnpublishedArtifactIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_activation_slot_SchemaVersion",
                table: "elsa_runtime_workflow_activation_slot",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_activation_slot_ScopeKeyHash_ActiveAc~",
                table: "elsa_runtime_workflow_activation_slot",
                columns: new[] { "ScopeKeyHash", "ActiveActivationUniquenessKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_activation_slot_ScopeKeyHash_SlotIdHa~",
                table: "elsa_runtime_workflow_activation_slot",
                columns: new[] { "ScopeKeyHash", "SlotIdHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_activation_slot_ScopeKeyHash_Workflow~",
                table: "elsa_runtime_workflow_activation_slot",
                columns: new[] { "ScopeKeyHash", "WorkflowDefinitionIdHash", "SlotNameHash", "SlotIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_executable_SchemaVersion",
                table: "elsa_runtime_workflow_executable",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_executable_ScopeKeyHash_ArtifactIdHas~",
                table: "elsa_runtime_workflow_executable",
                columns: new[] { "ScopeKeyHash", "ArtifactIdHash", "ArtifactId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_executable_coordination_SchemaVersion",
                table: "elsa_runtime_workflow_executable_coordination",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_executable_coordination_ScopeKeyHash_~",
                table: "elsa_runtime_workflow_executable_coordination",
                columns: new[] { "ScopeKeyHash", "ArtifactIdHash", "ArtifactId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_executable_dependency_SchemaVersion",
                table: "elsa_runtime_workflow_executable_dependency",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_executable_dependency_ScopeKeyHash_Ch~",
                table: "elsa_runtime_workflow_executable_dependency",
                columns: new[] { "ScopeKeyHash", "ChildArtifactIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_executable_root_write_lease_SchemaVer~",
                table: "elsa_runtime_workflow_executable_root_write_lease",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_executable_root_write_lease_ScopeKeyH~",
                table: "elsa_runtime_workflow_executable_root_write_lease",
                columns: new[] { "ScopeKeyHash", "ArtifactIdHash", "ArtifactId", "ExpiresAtUtcTicks" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_executable_source_reference_SchemaVer~",
                table: "elsa_runtime_workflow_executable_source_reference",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_executable_source_reference_ScopeKey~1",
                table: "elsa_runtime_workflow_executable_source_reference",
                columns: new[] { "ScopeKeyHash", "DefinitionIdHash", "DefinitionId" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_executable_source_reference_ScopeKey~2",
                table: "elsa_runtime_workflow_executable_source_reference",
                columns: new[] { "ScopeKeyHash", "DefinitionVersionIdHash", "DefinitionVersionId" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_executable_source_reference_ScopeKey~3",
                table: "elsa_runtime_workflow_executable_source_reference",
                columns: new[] { "ScopeKeyHash", "IsRetired", "ExpiresAtUtcTicks" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_executable_source_reference_ScopeKey~4",
                table: "elsa_runtime_workflow_executable_source_reference",
                columns: new[] { "ScopeKeyHash", "SourceReferenceIdHash", "SourceReferenceId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_executable_source_reference_ScopeKeyH~",
                table: "elsa_runtime_workflow_executable_source_reference",
                columns: new[] { "ScopeKeyHash", "ArtifactIdHash", "ArtifactId" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_test_scope_AccessScopeKeyHash_ScopeId~",
                table: "elsa_runtime_workflow_test_scope",
                columns: new[] { "AccessScopeKeyHash", "ScopeIdHash", "ScopeId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_test_scope_AccessScopeKeyHash_State_E~",
                table: "elsa_runtime_workflow_test_scope",
                columns: new[] { "AccessScopeKeyHash", "State", "ExpiresAtUtcTicks", "ScopeIdOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_test_scope_SchemaVersion",
                table: "elsa_runtime_workflow_test_scope",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_trigger_binding_SchemaVersion",
                table: "elsa_runtime_workflow_trigger_binding",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_trigger_binding_ScopeKeyHash_Activati~",
                table: "elsa_runtime_workflow_trigger_binding",
                columns: new[] { "ScopeKeyHash", "ActivationIdHash", "TriggerBindingIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_trigger_binding_ScopeKeyHash_Artifact~",
                table: "elsa_runtime_workflow_trigger_binding",
                columns: new[] { "ScopeKeyHash", "ArtifactIdHash", "TriggerBindingIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_trigger_binding_ScopeKeyHash_Stimulu~1",
                table: "elsa_runtime_workflow_trigger_binding",
                columns: new[] { "ScopeKeyHash", "StimulusTypeLookupKey", "IsActive", "TriggerBindingIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_trigger_binding_ScopeKeyHash_Stimulus~",
                table: "elsa_runtime_workflow_trigger_binding",
                columns: new[] { "ScopeKeyHash", "StimulusLookupKey", "IsActive", "TriggerBindingIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_trigger_binding_ScopeKeyHash_TriggerB~",
                table: "elsa_runtime_workflow_trigger_binding",
                columns: new[] { "ScopeKeyHash", "TriggerBindingIdHash", "TriggerBindingId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "__ElsaDatabaseIdentity_ElsaRuntime");

            migrationBuilder.DropTable(
                name: "__ElsaSchemaFinalization_ElsaRuntime");

            migrationBuilder.DropTable(
                name: "elsa_runtime_authored_event_cohort");

            migrationBuilder.DropTable(
                name: "elsa_runtime_event_publication");

            migrationBuilder.DropTable(
                name: "elsa_runtime_executable_activity_template");

            migrationBuilder.DropTable(
                name: "elsa_runtime_executable_activity_template_hash_claim");

            migrationBuilder.DropTable(
                name: "elsa_runtime_executable_pin");

            migrationBuilder.DropTable(
                name: "elsa_runtime_executable_pin_scan");

            migrationBuilder.DropTable(
                name: "elsa_runtime_executable_protection");

            migrationBuilder.DropTable(
                name: "elsa_runtime_ingress_reservation");

            migrationBuilder.DropTable(
                name: "elsa_runtime_post_commit_outbox");

            migrationBuilder.DropTable(
                name: "elsa_runtime_recurring_schedule_projection_state");

            migrationBuilder.DropTable(
                name: "elsa_runtime_recurring_trigger_schedule");

            migrationBuilder.DropTable(
                name: "elsa_runtime_registered_wait_ack");

            migrationBuilder.DropTable(
                name: "elsa_runtime_schedule_control");

            migrationBuilder.DropTable(
                name: "elsa_runtime_schedule_control_scan");

            migrationBuilder.DropTable(
                name: "elsa_runtime_schedule_cutover");

            migrationBuilder.DropTable(
                name: "elsa_runtime_schedule_occurrence");

            migrationBuilder.DropTable(
                name: "elsa_runtime_standalone_trigger");

            migrationBuilder.DropTable(
                name: "elsa_runtime_trigger_binding_projection_state");

            migrationBuilder.DropTable(
                name: "elsa_runtime_trigger_mutation");

            migrationBuilder.DropTable(
                name: "elsa_runtime_trigger_subscription");

            migrationBuilder.DropTable(
                name: "elsa_runtime_user_task");

            migrationBuilder.DropTable(
                name: "elsa_runtime_user_task_form");

            migrationBuilder.DropTable(
                name: "elsa_runtime_workflow_activation_slot");

            migrationBuilder.DropTable(
                name: "elsa_runtime_workflow_executable");

            migrationBuilder.DropTable(
                name: "elsa_runtime_workflow_executable_coordination");

            migrationBuilder.DropTable(
                name: "elsa_runtime_workflow_executable_dependency");

            migrationBuilder.DropTable(
                name: "elsa_runtime_workflow_executable_root_write_lease");

            migrationBuilder.DropTable(
                name: "elsa_runtime_workflow_executable_source_reference");

            migrationBuilder.DropTable(
                name: "elsa_runtime_workflow_test_scope");

            migrationBuilder.DropTable(
                name: "elsa_runtime_workflow_trigger_binding");
        }
    }
}
