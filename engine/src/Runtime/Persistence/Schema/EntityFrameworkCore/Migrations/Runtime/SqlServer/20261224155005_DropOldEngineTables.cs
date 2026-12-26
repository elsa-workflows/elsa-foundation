using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Migrations.Runtime.SqlServer
{
    /// <inheritdoc />
    public partial class DropOldEngineTables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "elsa_runtime_activity_execution_hierarchy");

            migrationBuilder.DropTable(
                name: "elsa_runtime_activity_execution_inspection");

            migrationBuilder.DropTable(
                name: "elsa_runtime_activity_execution_state");

            migrationBuilder.DropTable(
                name: "elsa_runtime_background_activity_work");

            migrationBuilder.DropTable(
                name: "elsa_runtime_bookmark_state");

            migrationBuilder.DropTable(
                name: "elsa_runtime_checkpoint_commit");

            migrationBuilder.DropTable(
                name: "elsa_runtime_durable_timer");

            migrationBuilder.DropTable(
                name: "elsa_runtime_durable_value_state");

            migrationBuilder.DropTable(
                name: "elsa_runtime_execution_liveness_state");

            migrationBuilder.DropTable(
                name: "elsa_runtime_history_activity");

            migrationBuilder.DropTable(
                name: "elsa_runtime_history_bookmark");

            migrationBuilder.DropTable(
                name: "elsa_runtime_history_bookmark_count");

            migrationBuilder.DropTable(
                name: "elsa_runtime_history_event");

            migrationBuilder.DropTable(
                name: "elsa_runtime_history_head");

            migrationBuilder.DropTable(
                name: "elsa_runtime_history_occurrence");

            migrationBuilder.DropTable(
                name: "elsa_runtime_history_occurrence_counter");

            migrationBuilder.DropTable(
                name: "elsa_runtime_history_occurrence_member");

            migrationBuilder.DropTable(
                name: "elsa_runtime_incident_state");

            migrationBuilder.DropTable(
                name: "elsa_runtime_model_execution");

            migrationBuilder.DropTable(
                name: "elsa_runtime_model_input");

            migrationBuilder.DropTable(
                name: "elsa_runtime_scheduler_poison");

            migrationBuilder.DropTable(
                name: "elsa_runtime_scheduler_state");

            migrationBuilder.DropTable(
                name: "elsa_runtime_scheduler_work_item");

            migrationBuilder.DropTable(
                name: "elsa_runtime_workflow_alteration_job");

            migrationBuilder.DropTable(
                name: "elsa_runtime_workflow_alteration_plan");

            migrationBuilder.DropTable(
                name: "elsa_runtime_workflow_dispatch");

            migrationBuilder.DropTable(
                name: "elsa_runtime_workflow_execution_state");

            migrationBuilder.DropTable(
                name: "elsa_runtime_workflow_hold_state");

            migrationBuilder.DropTable(
                name: "elsa_runtime_workflow_run_health_state");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "elsa_runtime_activity_execution_hierarchy",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ActivityExecutionId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    ActivityExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ActivityExecutionIdOrderKey = table.Column<string>(type: "nvarchar(655)", maxLength: 655, nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ExecutionScopeId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    ExecutionScopeIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ExecutionSequence = table.Column<long>(type: "bigint", nullable: false),
                    IsScopeRoot = table.Column<bool>(type: "bit", nullable: false),
                    ParentActivityExecutionId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    ParentActivityExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_activity_execution_hierarchy", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_activity_execution_inspection",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ActivityExecutionId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    ActivityExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ActivityExecutionIdOrderKey = table.Column<string>(type: "nvarchar(655)", maxLength: 655, nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ExecutionScopeId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    ExecutionScopeIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    SummaryExecutionSequence = table.Column<long>(type: "bigint", nullable: false),
                    SummaryScheduledAtOffsetMinutes = table.Column<int>(type: "int", nullable: false),
                    SummaryScheduledAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_activity_execution_inspection", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_activity_execution_state",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ActivityExecutionId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    ActivityExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ActivityExecutionIdOrderKey = table.Column<string>(type: "nvarchar(655)", maxLength: 655, nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ExecutionScopeId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    ExecutionScopeIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    ExecutionSequence = table.Column<long>(type: "bigint", nullable: false),
                    FirstCommitSequence = table.Column<long>(type: "bigint", nullable: true),
                    LastCommitSequence = table.Column<long>(type: "bigint", nullable: true),
                    LostUpdateWarningCount = table.Column<int>(type: "int", nullable: true),
                    ParentActivityExecutionId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    ParentActivityExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    ScheduledAtOffsetMinutes = table.Column<int>(type: "int", nullable: false),
                    ScheduledAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_activity_execution_state", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_background_activity_work",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ActivityExecutionId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    ActivityExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ClaimableAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    ClaimableIsEligible = table.Column<bool>(type: "bit", nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    RecordedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(684)", maxLength: 684, nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    UpdatedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    WorkId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    WorkIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_background_activity_work", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_bookmark_state",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ActivityExecutionId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    BookmarkId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    BookmarkIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    BookmarkIdOrderKey = table.Column<string>(type: "nvarchar(645)", maxLength: 645, nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedAtOffsetMinutes = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    ExecutableNodeId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    ExpiresAtOffsetMinutes = table.Column<int>(type: "int", nullable: true),
                    ExpiresAtUtcTicks = table.Column<long>(type: "bigint", nullable: true),
                    MetadataJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    PayloadJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ResumeTargetId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    StimulusHash = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    StimulusLookupKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    StimulusType = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    StimulusTypeLookupKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionIdOrderKey = table.Column<string>(type: "nvarchar(645)", maxLength: 645, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_bookmark_state", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_checkpoint_commit",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(264)", maxLength: 264, nullable: false),
                    CommitId = table.Column<string>(type: "nvarchar(1200)", maxLength: 1200, nullable: false),
                    CommitIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ConsumedSchedulerWorkItemIdsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Fingerprint = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    OccurredAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    PendingPostCommitWorkIdsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(684)", maxLength: 684, nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(344)", maxLength: 344, nullable: false),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionIdOrderKey = table.Column<string>(type: "nvarchar(516)", maxLength: 516, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_checkpoint_commit", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_durable_timer",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ClaimOrderKey = table.Column<string>(type: "nvarchar(84)", maxLength: 84, nullable: false),
                    ClaimOwnerId = table.Column<string>(type: "nvarchar(max)", maxLength: 344, nullable: true),
                    ClaimToken = table.Column<long>(type: "bigint", nullable: false),
                    ClaimedAtOffsetMinutes = table.Column<int>(type: "int", nullable: true),
                    ClaimedAtUtcTicks = table.Column<long>(type: "bigint", nullable: true),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedAtOffsetMinutes = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    DueTimeOffsetMinutes = table.Column<int>(type: "int", nullable: false),
                    DueTimeUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    FailureCount = table.Column<int>(type: "int", nullable: false),
                    HistoryPending = table.Column<bool>(type: "bit", nullable: false),
                    HistoryRetired = table.Column<bool>(type: "bit", nullable: false),
                    HistoryRevision = table.Column<long>(type: "bigint", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(max)", maxLength: 684, nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    StimulusHash = table.Column<string>(type: "nvarchar(max)", maxLength: 1200, nullable: false),
                    StimulusType = table.Column<string>(type: "nvarchar(max)", maxLength: 684, nullable: false),
                    TimerId = table.Column<string>(type: "nvarchar(344)", maxLength: 344, nullable: false),
                    TimerIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    TimerIdOrderKey = table.Column<string>(type: "nvarchar(516)", maxLength: 516, nullable: false),
                    VisibleAfterOffsetMinutes = table.Column<int>(type: "int", nullable: true),
                    VisibleAfterUtcTicks = table.Column<long>(type: "bigint", nullable: true),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(344)", maxLength: 344, nullable: false),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionIdOrderKey = table.Column<string>(type: "nvarchar(516)", maxLength: 516, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_durable_timer", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_durable_value_state",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(264)", maxLength: 264, nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    DurableValueId = table.Column<string>(type: "nvarchar(344)", maxLength: 344, nullable: false),
                    DurableValueIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    DurableValueIdOrderKey = table.Column<string>(type: "nvarchar(516)", maxLength: 516, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(max)", maxLength: 684, nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(344)", maxLength: 344, nullable: false),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionIdOrderKey = table.Column<string>(type: "nvarchar(516)", maxLength: 516, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_durable_value_state", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_execution_liveness_state",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    HasOperationalOwner = table.Column<bool>(type: "bit", nullable: false),
                    HeartbeatOwnerId = table.Column<string>(type: "nvarchar(344)", maxLength: 344, nullable: true),
                    HeartbeatRecordedAtUtcTicks = table.Column<long>(type: "bigint", nullable: true),
                    InterruptedAtUtcTicks = table.Column<long>(type: "bigint", nullable: true),
                    InterruptedStatus = table.Column<int>(type: "int", nullable: true),
                    LeaseAcquiredAtUtcTicks = table.Column<long>(type: "bigint", nullable: true),
                    LeaseExpiresAtUtcTicks = table.Column<long>(type: "bigint", nullable: true),
                    LeaseOwnerId = table.Column<string>(type: "nvarchar(344)", maxLength: 344, nullable: true),
                    OperationalStateId = table.Column<string>(type: "nvarchar(344)", maxLength: 344, nullable: false),
                    OperationalStateIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    OperationalStateIdOrderKey = table.Column<string>(type: "nvarchar(516)", maxLength: 516, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(max)", maxLength: 684, nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    TimerHistoryOwnerJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(344)", maxLength: 344, nullable: false),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionIdOrderKey = table.Column<string>(type: "nvarchar(516)", maxLength: 516, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_execution_liveness_state", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_history_activity",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ActivityExecutionId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ActivityExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ParentActivityExecutionId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_history_activity", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_history_bookmark",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ActivityExecutionId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ActivityExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    BookmarkId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    BookmarkIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    FirstRecordedSequence = table.Column<long>(type: "bigint", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_history_bookmark", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_history_bookmark_count",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ActiveCount = table.Column<long>(type: "bigint", nullable: false),
                    ActivityExecutionId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ActivityExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    TotalCount = table.Column<long>(type: "bigint", nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_history_bookmark_count", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_history_event",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ActivityExecutionId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ActivityExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    BookmarkId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    BookmarkIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    CandidateFingerprint = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Category = table.Column<int>(type: "int", nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    HistoryEventId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    HistoryEventIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    IsPurged = table.Column<bool>(type: "bit", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    NameHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Sequence = table.Column<long>(type: "bigint", nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_history_event", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_history_head",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    FirstSequence = table.Column<long>(type: "bigint", nullable: false),
                    LastSequence = table.Column<long>(type: "bigint", nullable: false),
                    PurgedThroughSequence = table.Column<long>(type: "bigint", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_history_head", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_history_occurrence",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ActivityExecutionId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ActivityExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    AncestryKnown = table.Column<bool>(type: "bit", nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    FirstHistoryEventId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    FirstSequence = table.Column<long>(type: "bigint", nullable: false),
                    ParentActivityExecutionId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_history_occurrence", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_history_occurrence_counter",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ActivityScopeId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ActivityScopeIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CoveredThroughSequence = table.Column<long>(type: "bigint", nullable: false),
                    FirstUnknownObservationSequence = table.Column<long>(type: "bigint", nullable: true),
                    NextOrdinal = table.Column<long>(type: "bigint", nullable: false),
                    ProjectionStartsAtSequence = table.Column<long>(type: "bigint", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_history_occurrence_counter", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_history_occurrence_member",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ActivityExecutionId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ActivityExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ActivityScopeId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    FirstSequence = table.Column<long>(type: "bigint", nullable: false),
                    Ordinal = table.Column<long>(type: "bigint", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ScopeOwnerId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_history_occurrence_member", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_incident_state",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    IncidentId = table.Column<string>(type: "nvarchar(344)", maxLength: 344, nullable: false),
                    IncidentIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    IncidentIdOrderKey = table.Column<string>(type: "nvarchar(516)", maxLength: 516, nullable: false),
                    ResolvedAtUtcTicks = table.Column<long>(type: "bigint", nullable: true),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(max)", maxLength: 684, nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Severity = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(344)", maxLength: 344, nullable: false),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionIdOrderKey = table.Column<string>(type: "nvarchar(516)", maxLength: 516, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_incident_state", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_model_execution",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ArtifactIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ExecutionId = table.Column<string>(type: "nvarchar(344)", maxLength: 344, nullable: false),
                    ExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ExecutionIdOrderKey = table.Column<string>(type: "nvarchar(516)", maxLength: 516, nullable: false),
                    Lifecycle = table.Column<int>(type: "int", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(684)", maxLength: 684, nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_model_execution", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_model_input",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ExecutionId = table.Column<string>(type: "nvarchar(344)", maxLength: 344, nullable: false),
                    ExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    InputId = table.Column<string>(type: "nvarchar(344)", maxLength: 344, nullable: false),
                    InputIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(684)", maxLength: 684, nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_model_input", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_scheduler_poison",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    FirstFailedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    LastFailedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(max)", maxLength: 684, nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkItemId = table.Column<string>(type: "nvarchar(1200)", maxLength: 1200, nullable: false),
                    WorkItemIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkItemIdOrderKey = table.Column<string>(type: "nvarchar(516)", maxLength: 516, nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(344)", maxLength: 344, nullable: false),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionIdOrderKey = table.Column<string>(type: "nvarchar(516)", maxLength: 516, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_scheduler_poison", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_scheduler_state",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Collection = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(max)", maxLength: 684, nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(344)", maxLength: 344, nullable: false),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionIdOrderKey = table.Column<string>(type: "nvarchar(516)", maxLength: 516, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_scheduler_state", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_scheduler_work_item",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ClaimOwnerId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ClaimToken = table.Column<long>(type: "bigint", nullable: false),
                    ClaimedAtOffsetMinutes = table.Column<int>(type: "int", nullable: true),
                    ClaimedAtUtcTicks = table.Column<long>(type: "bigint", nullable: true),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    EnqueuedAtOffsetMinutes = table.Column<int>(type: "int", nullable: false),
                    EnqueuedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    RecordedAtOffsetMinutes = table.Column<int>(type: "int", nullable: false),
                    RecordedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(max)", maxLength: 684, nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    VisibleAfterOffsetMinutes = table.Column<int>(type: "int", nullable: true),
                    VisibleAfterUtcTicks = table.Column<long>(type: "bigint", nullable: true),
                    WorkItemId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    WorkItemIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkOrderKey = table.Column<string>(type: "nvarchar(170)", maxLength: 170, nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(344)", maxLength: 344, nullable: false),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionIdOrderKey = table.Column<string>(type: "nvarchar(516)", maxLength: 516, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_scheduler_work_item", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_workflow_alteration_job",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    CaptureOrdinal = table.Column<long>(type: "bigint", nullable: false),
                    CheckpointCommitId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    CheckpointCommitIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    ClaimableAtUtcTicks = table.Column<long>(type: "bigint", nullable: true),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    JobId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    JobIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    JobIdOrderKey = table.Column<string>(type: "nvarchar(536)", maxLength: 536, nullable: false),
                    PlanId = table.Column<string>(type: "nvarchar(684)", maxLength: 684, nullable: false),
                    PlanIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(684)", maxLength: 684, nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    TenantPartition = table.Column<string>(type: "nvarchar(684)", maxLength: 684, nullable: false),
                    TenantPartitionHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(684)", maxLength: 684, nullable: false),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionIdOrderKey = table.Column<string>(type: "nvarchar(536)", maxLength: 536, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_workflow_alteration_job", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_workflow_alteration_plan",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    ActiveOrderKey = table.Column<string>(type: "nvarchar(536)", maxLength: 536, nullable: false),
                    CleanupCompletedAtUtcTicks = table.Column<long>(type: "bigint", nullable: true),
                    CleanupDeletedCount = table.Column<long>(type: "bigint", nullable: false),
                    CleanupSafeFailureJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    CleanupTerminalStatus = table.Column<int>(type: "int", nullable: true),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    PlanId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    PlanIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    PlanIdOrderKey = table.Column<string>(type: "nvarchar(536)", maxLength: 536, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(684)", maxLength: 684, nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    TenantIdempotencyKey = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    TenantIdempotencyKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_workflow_alteration_plan", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_workflow_dispatch",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ChildArtifactId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ChildArtifactIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ChildArtifactIdOrderKey = table.Column<string>(type: "nvarchar(196)", maxLength: 196, nullable: false),
                    ChildWorkflowExecutionId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ChildWorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ChildWorkflowExecutionIdOrderKey = table.Column<string>(type: "nvarchar(196)", maxLength: 196, nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    DispatchId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    DispatchIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    DispatchIdOrderKey = table.Column<string>(type: "nvarchar(1800)", maxLength: 1800, nullable: false),
                    Mode = table.Column<int>(type: "int", nullable: false),
                    ParentActivityExecutionId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ParentActivityExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ParentActivityExecutionIdOrderKey = table.Column<string>(type: "nvarchar(196)", maxLength: 196, nullable: false),
                    ParentWorkflowExecutionId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ParentWorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ParentWorkflowExecutionIdOrderKey = table.Column<string>(type: "nvarchar(196)", maxLength: 196, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(max)", maxLength: 684, nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    TenantId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    TenantIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    TestScopeId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    TestScopeIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    TestScopeIdOrderKey = table.Column<string>(type: "nvarchar(196)", maxLength: 196, nullable: true),
                    UpdatedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_workflow_dispatch", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_workflow_execution_state",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ArtifactId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    ArtifactIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ArtifactIdOrderKey = table.Column<string>(type: "nvarchar(516)", maxLength: 516, nullable: false),
                    AuthorityPartitionKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CorrelationId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    CorrelationIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    DefinitionId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    DefinitionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    RunKind = table.Column<int>(type: "int", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(684)", maxLength: 684, nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    SortTimestampUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    TenantId = table.Column<string>(type: "nvarchar(684)", maxLength: 684, nullable: true),
                    TenantIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionIdOrderKey = table.Column<string>(type: "nvarchar(516)", maxLength: 516, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_workflow_execution_state", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_workflow_hold_state",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ControlPlaneStateId = table.Column<string>(type: "nvarchar(344)", maxLength: 344, nullable: false),
                    ControlPlaneStateIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ControlPlaneStateIdOrderKey = table.Column<string>(type: "nvarchar(516)", maxLength: 516, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(max)", maxLength: 684, nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(344)", maxLength: 344, nullable: true),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    WorkflowExecutionIdOrderKey = table.Column<string>(type: "nvarchar(516)", maxLength: 516, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_workflow_hold_state", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_runtime_workflow_run_health_state",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(264)", maxLength: 264, nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    DefinitionId = table.Column<string>(type: "nvarchar(344)", maxLength: 344, nullable: false),
                    DefinitionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    DefinitionIdOrderKey = table.Column<string>(type: "nvarchar(516)", maxLength: 516, nullable: false),
                    IncidentBearingCount = table.Column<long>(type: "bigint", nullable: false),
                    IncidentCount = table.Column<long>(type: "bigint", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    RunKind = table.Column<int>(type: "int", nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(max)", maxLength: 684, nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    StartedAtOffsetMinutes = table.Column<int>(type: "int", nullable: true),
                    StartedAtUtcTicks = table.Column<long>(type: "bigint", nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(344)", maxLength: 344, nullable: false),
                    WorkflowExecutionIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    WorkflowExecutionIdOrderKey = table.Column<string>(type: "nvarchar(516)", maxLength: 516, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_workflow_run_health_state", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_activity_execution_hierarchy_SchemaVersion",
                table: "elsa_runtime_activity_execution_hierarchy",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_activity_execution_hierarchy_ScopeKeyHash_WorkflowExecutionIdHash_ExecutionScopeIdHash_IsScopeRoot_ExecutionSeq~",
                table: "elsa_runtime_activity_execution_hierarchy",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "ExecutionScopeIdHash", "IsScopeRoot", "ExecutionSequence" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_activity_execution_hierarchy_ScopeKeyHash_WorkflowExecutionIdHash_ExecutionSequence",
                table: "elsa_runtime_activity_execution_hierarchy",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "ExecutionSequence" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_activity_execution_inspection_SchemaVersion",
                table: "elsa_runtime_activity_execution_inspection",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_activity_execution_inspection_ScopeKeyHash_WorkflowExecutionIdHash_SummaryExecutionSequence_SummaryScheduledAtU~",
                table: "elsa_runtime_activity_execution_inspection",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "SummaryExecutionSequence", "SummaryScheduledAtUtcTicks" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_activity_execution_state_commit_range",
                table: "elsa_runtime_activity_execution_state",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "FirstCommitSequence", "LastCommitSequence" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_activity_execution_state_SchemaVersion",
                table: "elsa_runtime_activity_execution_state",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_activity_execution_state_ScopeKeyHash_WorkflowExecutionIdHash",
                table: "elsa_runtime_activity_execution_state",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_activity_execution_state_ScopeKeyHash_WorkflowExecutionIdHash_ParentActivityExecutionIdHash",
                table: "elsa_runtime_activity_execution_state",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "ParentActivityExecutionIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_background_activity_work_SchemaVersion",
                table: "elsa_runtime_background_activity_work",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_background_activity_work_ScopeKeyHash_ClaimableIsEligible_ClaimableAtUtcTicks_RecordedAtUtcTicks",
                table: "elsa_runtime_background_activity_work",
                columns: new[] { "ScopeKeyHash", "ClaimableIsEligible", "ClaimableAtUtcTicks", "RecordedAtUtcTicks" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_background_activity_work_ScopeKeyHash_Status_UpdatedAtUtcTicks",
                table: "elsa_runtime_background_activity_work",
                columns: new[] { "ScopeKeyHash", "Status", "UpdatedAtUtcTicks" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_background_activity_work_ScopeKeyHash_WorkflowExecutionIdHash_Status_UpdatedAtUtcTicks",
                table: "elsa_runtime_background_activity_work",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "Status", "UpdatedAtUtcTicks" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_background_activity_work_ScopeKeyHash_WorkflowExecutionIdHash_WorkIdHash",
                table: "elsa_runtime_background_activity_work",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "WorkIdHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_bookmark_state_route_convergence",
                table: "elsa_runtime_bookmark_state",
                columns: new[] { "ScopeKeyHash", "StimulusTypeLookupKey", "ExpiresAtUtcTicks" })
                .Annotation("SqlServer:Include", new[] { "StimulusLookupKey", "StimulusHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_bookmark_state_SchemaVersion",
                table: "elsa_runtime_bookmark_state",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_bookmark_state_ScopeKeyHash_StimulusLookupKey",
                table: "elsa_runtime_bookmark_state",
                columns: new[] { "ScopeKeyHash", "StimulusLookupKey" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_bookmark_state_ScopeKeyHash_StimulusTypeLookupKey",
                table: "elsa_runtime_bookmark_state",
                columns: new[] { "ScopeKeyHash", "StimulusTypeLookupKey" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_bookmark_state_ScopeKeyHash_WorkflowExecutionIdHash",
                table: "elsa_runtime_bookmark_state",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_checkpoint_commit_SchemaVersion",
                table: "elsa_runtime_checkpoint_commit",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_checkpoint_commit_ScopeKeyHash_CommitIdHash",
                table: "elsa_runtime_checkpoint_commit",
                columns: new[] { "ScopeKeyHash", "CommitIdHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_checkpoint_commit_ScopeKeyHash_WorkflowExecutionIdHash",
                table: "elsa_runtime_checkpoint_commit",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_durable_timer_SchemaVersion",
                table: "elsa_runtime_durable_timer",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_durable_timer_ScopeKeyHash_ClaimOrderKey",
                table: "elsa_runtime_durable_timer",
                columns: new[] { "ScopeKeyHash", "ClaimOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_durable_timer_ScopeKeyHash_DueTimeUtcTicks_TimerIdOrderKey",
                table: "elsa_runtime_durable_timer",
                columns: new[] { "ScopeKeyHash", "DueTimeUtcTicks", "TimerIdOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_durable_timer_ScopeKeyHash_WorkflowExecutionIdHash_TimerIdHash",
                table: "elsa_runtime_durable_timer",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "TimerIdHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_durable_timer_ScopeKeyHash_WorkflowExecutionIdHash_TimerIdOrderKey",
                table: "elsa_runtime_durable_timer",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "TimerIdOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_runtime_timer_history_pending",
                table: "elsa_runtime_durable_timer",
                columns: new[] { "ScopeKeyHash", "HistoryPending", "WorkflowExecutionIdHash", "TimerIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_runtime_timer_live_claim",
                table: "elsa_runtime_durable_timer",
                columns: new[] { "ScopeKeyHash", "HistoryRetired", "ClaimOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_runtime_timer_live_due",
                table: "elsa_runtime_durable_timer",
                columns: new[] { "ScopeKeyHash", "HistoryRetired", "DueTimeUtcTicks", "TimerIdOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_runtime_timer_run_history_active",
                table: "elsa_runtime_durable_timer",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "HistoryRetired", "HistoryRevision", "TimerIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_runtime_timer_run_history_pending",
                table: "elsa_runtime_durable_timer",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "HistoryPending", "HistoryRetired", "TimerIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_durable_value_state_SchemaVersion",
                table: "elsa_runtime_durable_value_state",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_durable_value_state_ScopeKeyHash_DurableValueIdOrderKey",
                table: "elsa_runtime_durable_value_state",
                columns: new[] { "ScopeKeyHash", "DurableValueIdOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_durable_value_state_ScopeKeyHash_WorkflowExecutionIdHash_DurableValueIdHash",
                table: "elsa_runtime_durable_value_state",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "DurableValueIdHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_execution_liveness_state_SchemaVersion",
                table: "elsa_runtime_execution_liveness_state",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_execution_liveness_state_ScopeKeyHash_HeartbeatRecordedAtUtcTicks_WorkflowExecutionIdOrderKey_OperationalStateI~",
                table: "elsa_runtime_execution_liveness_state",
                columns: new[] { "ScopeKeyHash", "HeartbeatRecordedAtUtcTicks", "WorkflowExecutionIdOrderKey", "OperationalStateIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_execution_liveness_state_ScopeKeyHash_InterruptedStatus_InterruptedAtUtcTicks_WorkflowExecutionIdOrderKey_Opera~",
                table: "elsa_runtime_execution_liveness_state",
                columns: new[] { "ScopeKeyHash", "InterruptedStatus", "InterruptedAtUtcTicks", "WorkflowExecutionIdOrderKey", "OperationalStateIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_execution_liveness_state_ScopeKeyHash_LeaseAcquiredAtUtcTicks_WorkflowExecutionIdOrderKey_OperationalStateIdHash",
                table: "elsa_runtime_execution_liveness_state",
                columns: new[] { "ScopeKeyHash", "LeaseAcquiredAtUtcTicks", "WorkflowExecutionIdOrderKey", "OperationalStateIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_execution_liveness_state_ScopeKeyHash_LeaseExpiresAtUtcTicks_WorkflowExecutionIdOrderKey_OperationalStateIdHash",
                table: "elsa_runtime_execution_liveness_state",
                columns: new[] { "ScopeKeyHash", "LeaseExpiresAtUtcTicks", "WorkflowExecutionIdOrderKey", "OperationalStateIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_execution_liveness_state_ScopeKeyHash_WorkflowExecutionIdHash_OperationalStateIdHash",
                table: "elsa_runtime_execution_liveness_state",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "OperationalStateIdHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_execution_liveness_state_ScopeKeyHash_WorkflowExecutionIdOrderKey_OperationalStateIdHash",
                table: "elsa_runtime_execution_liveness_state",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdOrderKey", "OperationalStateIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_history_activity_SchemaVersion",
                table: "elsa_runtime_history_activity",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_runtime_history_activity_owner",
                table: "elsa_runtime_history_activity",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "ActivityExecutionIdHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_history_bookmark_SchemaVersion",
                table: "elsa_runtime_history_bookmark",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_runtime_history_bookmark_activity",
                table: "elsa_runtime_history_bookmark",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "ActivityExecutionIdHash", "FirstRecordedSequence" });

            migrationBuilder.CreateIndex(
                name: "IX_runtime_history_bookmark_id",
                table: "elsa_runtime_history_bookmark",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "BookmarkIdHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_runtime_history_bookmark_sequence",
                table: "elsa_runtime_history_bookmark",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "FirstRecordedSequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_history_bookmark_count_SchemaVersion",
                table: "elsa_runtime_history_bookmark_count",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_runtime_history_bookmark_count_owner",
                table: "elsa_runtime_history_bookmark_count",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "ActivityExecutionIdHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_history_event_SchemaVersion",
                table: "elsa_runtime_history_event",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_runtime_history_event_activity",
                table: "elsa_runtime_history_event",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "ActivityExecutionIdHash", "Sequence" });

            migrationBuilder.CreateIndex(
                name: "IX_runtime_history_event_bookmark",
                table: "elsa_runtime_history_event",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "BookmarkIdHash", "Sequence" });

            migrationBuilder.CreateIndex(
                name: "IX_runtime_history_event_category",
                table: "elsa_runtime_history_event",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "Category", "Sequence" });

            migrationBuilder.CreateIndex(
                name: "IX_runtime_history_event_id",
                table: "elsa_runtime_history_event",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "HistoryEventIdHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_runtime_history_event_kind",
                table: "elsa_runtime_history_event",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "NameHash", "Sequence" });

            migrationBuilder.CreateIndex(
                name: "IX_runtime_history_event_sequence",
                table: "elsa_runtime_history_event",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_history_head_SchemaVersion",
                table: "elsa_runtime_history_head",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_runtime_history_head_scope_run",
                table: "elsa_runtime_history_head",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_history_occurrence_SchemaVersion",
                table: "elsa_runtime_history_occurrence",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_runtime_history_occurrence_ancestry",
                table: "elsa_runtime_history_occurrence",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "AncestryKnown", "FirstSequence" });

            migrationBuilder.CreateIndex(
                name: "IX_runtime_history_occurrence_first",
                table: "elsa_runtime_history_occurrence",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "FirstSequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_runtime_history_occurrence_identity",
                table: "elsa_runtime_history_occurrence",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "ActivityExecutionIdHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_history_occurrence_counter_SchemaVersion",
                table: "elsa_runtime_history_occurrence_counter",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_runtime_history_occurrence_counter_scope",
                table: "elsa_runtime_history_occurrence_counter",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "ActivityScopeIdHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_history_occurrence_member_SchemaVersion",
                table: "elsa_runtime_history_occurrence_member",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_runtime_history_occurrence_anchor",
                table: "elsa_runtime_history_occurrence_member",
                columns: new[] { "ScopeOwnerId", "ActivityExecutionIdHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_runtime_history_occurrence_bound",
                table: "elsa_runtime_history_occurrence_member",
                columns: new[] { "ScopeOwnerId", "FirstSequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_runtime_history_occurrence_member_run",
                table: "elsa_runtime_history_occurrence_member",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_runtime_history_occurrence_ordinal",
                table: "elsa_runtime_history_occurrence_member",
                columns: new[] { "ScopeOwnerId", "Ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_incident_state_SchemaVersion",
                table: "elsa_runtime_incident_state",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_incident_state_ScopeKeyHash_Status_CreatedAtUtcTicks_WorkflowExecutionIdOrderKey_IncidentIdHash",
                table: "elsa_runtime_incident_state",
                columns: new[] { "ScopeKeyHash", "Status", "CreatedAtUtcTicks", "WorkflowExecutionIdOrderKey", "IncidentIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_incident_state_ScopeKeyHash_WorkflowExecutionIdHash_IncidentIdHash",
                table: "elsa_runtime_incident_state",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "IncidentIdHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_incident_state_ScopeKeyHash_WorkflowExecutionIdOrderKey_IncidentIdHash",
                table: "elsa_runtime_incident_state",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdOrderKey", "IncidentIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_model_execution_SchemaVersion",
                table: "elsa_runtime_model_execution",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_model_execution_ScopeKeyHash_ArtifactIdHash",
                table: "elsa_runtime_model_execution",
                columns: new[] { "ScopeKeyHash", "ArtifactIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_model_execution_ScopeKeyHash_ExecutionIdHash",
                table: "elsa_runtime_model_execution",
                columns: new[] { "ScopeKeyHash", "ExecutionIdHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_model_execution_ScopeKeyHash_ExecutionIdOrderKey",
                table: "elsa_runtime_model_execution",
                columns: new[] { "ScopeKeyHash", "ExecutionIdOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_model_input_SchemaVersion",
                table: "elsa_runtime_model_input",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_model_input_ScopeKeyHash_ExecutionIdHash_InputIdHash",
                table: "elsa_runtime_model_input",
                columns: new[] { "ScopeKeyHash", "ExecutionIdHash", "InputIdHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_scheduler_poison_SchemaVersion",
                table: "elsa_runtime_scheduler_poison",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_scheduler_poison_ScopeKeyHash_WorkflowExecutionIdHash_FirstFailedAtUtcTicks_LastFailedAtUtcTicks_WorkItemIdOrde~",
                table: "elsa_runtime_scheduler_poison",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "FirstFailedAtUtcTicks", "LastFailedAtUtcTicks", "WorkItemIdOrderKey", "WorkItemIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_scheduler_poison_ScopeKeyHash_WorkflowExecutionIdHash_WorkItemIdHash",
                table: "elsa_runtime_scheduler_poison",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "WorkItemIdHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_scheduler_state_SchemaVersion",
                table: "elsa_runtime_scheduler_state",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_scheduler_state_ScopeKeyHash_WorkflowExecutionIdHash_WorkflowExecutionId",
                table: "elsa_runtime_scheduler_state",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "WorkflowExecutionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_scheduler_state_ScopeKeyHash_WorkflowExecutionIdOrderKey",
                table: "elsa_runtime_scheduler_state",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_scheduler_work_item_SchemaVersion",
                table: "elsa_runtime_scheduler_work_item",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_scheduler_work_item_ScopeKeyHash_WorkflowExecutionIdHash_VisibleAfterUtcTicks_WorkOrderKey",
                table: "elsa_runtime_scheduler_work_item",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "VisibleAfterUtcTicks", "WorkOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_scheduler_work_item_ScopeKeyHash_WorkflowExecutionIdHash_WorkItemIdHash",
                table: "elsa_runtime_scheduler_work_item",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "WorkItemIdHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_scheduler_work_item_ScopeKeyHash_WorkflowExecutionIdHash_WorkOrderKey",
                table: "elsa_runtime_scheduler_work_item",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "WorkOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_scheduler_work_item_ScopeKeyHash_WorkflowExecutionIdOrderKey_WorkflowExecutionIdHash",
                table: "elsa_runtime_scheduler_work_item",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdOrderKey", "WorkflowExecutionIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_alteration_job_SchemaVersion",
                table: "elsa_runtime_workflow_alteration_job",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_alteration_job_ScopeKeyHash_CheckpointCommitIdHash_CheckpointCommitId",
                table: "elsa_runtime_workflow_alteration_job",
                columns: new[] { "ScopeKeyHash", "CheckpointCommitIdHash", "CheckpointCommitId" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_alteration_job_ScopeKeyHash_JobIdHash_JobId",
                table: "elsa_runtime_workflow_alteration_job",
                columns: new[] { "ScopeKeyHash", "JobIdHash", "JobId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_alteration_job_ScopeKeyHash_PlanIdHash_CaptureOrdinal_JobIdOrderKey",
                table: "elsa_runtime_workflow_alteration_job",
                columns: new[] { "ScopeKeyHash", "PlanIdHash", "CaptureOrdinal", "JobIdOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_alteration_job_ScopeKeyHash_PlanIdHash_Status_ClaimableAtUtcTicks_JobIdOrderKey",
                table: "elsa_runtime_workflow_alteration_job",
                columns: new[] { "ScopeKeyHash", "PlanIdHash", "Status", "ClaimableAtUtcTicks", "JobIdOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_alteration_job_workflow",
                table: "elsa_runtime_workflow_alteration_job",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_alteration_plan_SchemaVersion",
                table: "elsa_runtime_workflow_alteration_plan",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_alteration_plan_ScopeKeyHash_PlanIdHash_PlanId",
                table: "elsa_runtime_workflow_alteration_plan",
                columns: new[] { "ScopeKeyHash", "PlanIdHash", "PlanId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_alteration_plan_ScopeKeyHash_Status_ActiveOrderKey",
                table: "elsa_runtime_workflow_alteration_plan",
                columns: new[] { "ScopeKeyHash", "Status", "ActiveOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_alteration_plan_ScopeKeyHash_TenantIdempotencyKeyHash_TenantIdempotencyKey",
                table: "elsa_runtime_workflow_alteration_plan",
                columns: new[] { "ScopeKeyHash", "TenantIdempotencyKeyHash", "TenantIdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_dispatch_SchemaVersion",
                table: "elsa_runtime_workflow_dispatch",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_dispatch_ScopeKeyHash_ChildWorkflowExecutionIdHash_CreatedAtUtcTicks",
                table: "elsa_runtime_workflow_dispatch",
                columns: new[] { "ScopeKeyHash", "ChildWorkflowExecutionIdHash", "CreatedAtUtcTicks" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_dispatch_ScopeKeyHash_DispatchIdHash",
                table: "elsa_runtime_workflow_dispatch",
                columns: new[] { "ScopeKeyHash", "DispatchIdHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_dispatch_ScopeKeyHash_ParentWorkflowExecutionIdHash_CreatedAtUtcTicks",
                table: "elsa_runtime_workflow_dispatch",
                columns: new[] { "ScopeKeyHash", "ParentWorkflowExecutionIdHash", "CreatedAtUtcTicks" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_dispatch_ScopeKeyHash_Status_CreatedAtUtcTicks",
                table: "elsa_runtime_workflow_dispatch",
                columns: new[] { "ScopeKeyHash", "Status", "CreatedAtUtcTicks" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_dispatch_ScopeKeyHash_TestScopeIdHash_CreatedAtUtcTicks",
                table: "elsa_runtime_workflow_dispatch",
                columns: new[] { "ScopeKeyHash", "TestScopeIdHash", "CreatedAtUtcTicks" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_execution_state_SchemaVersion",
                table: "elsa_runtime_workflow_execution_state",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_execution_state_ScopeKeyHash_ArtifactIdHash",
                table: "elsa_runtime_workflow_execution_state",
                columns: new[] { "ScopeKeyHash", "ArtifactIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_execution_state_ScopeKeyHash_SortTimestampUtcTicks_WorkflowExecutionIdOrderKey",
                table: "elsa_runtime_workflow_execution_state",
                columns: new[] { "ScopeKeyHash", "SortTimestampUtcTicks", "WorkflowExecutionIdOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_execution_state_ScopeKeyHash_Status_SortTimestampUtcTicks_WorkflowExecutionIdOrderKey",
                table: "elsa_runtime_workflow_execution_state",
                columns: new[] { "ScopeKeyHash", "Status", "SortTimestampUtcTicks", "WorkflowExecutionIdOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_execution_state_ScopeKeyHash_TenantIdHash_AuthorityPartitionKey_WorkflowExecutionIdOrderKey",
                table: "elsa_runtime_workflow_execution_state",
                columns: new[] { "ScopeKeyHash", "TenantIdHash", "AuthorityPartitionKey", "WorkflowExecutionIdOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_execution_state_ScopeKeyHash_WorkflowExecutionIdHash_WorkflowExecutionId",
                table: "elsa_runtime_workflow_execution_state",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "WorkflowExecutionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_hold_state_SchemaVersion",
                table: "elsa_runtime_workflow_hold_state",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_hold_state_ScopeKeyHash_ControlPlaneStateIdHash",
                table: "elsa_runtime_workflow_hold_state",
                columns: new[] { "ScopeKeyHash", "ControlPlaneStateIdHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_hold_state_ScopeKeyHash_ControlPlaneStateIdOrderKey",
                table: "elsa_runtime_workflow_hold_state",
                columns: new[] { "ScopeKeyHash", "ControlPlaneStateIdOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_hold_state_ScopeKeyHash_WorkflowExecutionIdHash_WorkflowExecutionIdOrderKey",
                table: "elsa_runtime_workflow_hold_state",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "WorkflowExecutionIdOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_run_health_state_SchemaVersion",
                table: "elsa_runtime_workflow_run_health_state",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_run_health_state_ScopeKeyHash_DefinitionIdHash_StartedAtUtcTicks_WorkflowExecutionIdOrderKey",
                table: "elsa_runtime_workflow_run_health_state",
                columns: new[] { "ScopeKeyHash", "DefinitionIdHash", "StartedAtUtcTicks", "WorkflowExecutionIdOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_run_health_state_ScopeKeyHash_RunKind_Status_DefinitionIdHash_StartedAtUtcTicks_WorkflowExecutionIdOrd~",
                table: "elsa_runtime_workflow_run_health_state",
                columns: new[] { "ScopeKeyHash", "RunKind", "Status", "DefinitionIdHash", "StartedAtUtcTicks", "WorkflowExecutionIdOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_run_health_state_ScopeKeyHash_StartedAtUtcTicks_WorkflowExecutionIdOrderKey",
                table: "elsa_runtime_workflow_run_health_state",
                columns: new[] { "ScopeKeyHash", "StartedAtUtcTicks", "WorkflowExecutionIdOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_run_health_state_ScopeKeyHash_Status_StartedAtUtcTicks_WorkflowExecutionIdOrderKey",
                table: "elsa_runtime_workflow_run_health_state",
                columns: new[] { "ScopeKeyHash", "Status", "StartedAtUtcTicks", "WorkflowExecutionIdOrderKey" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_run_health_state_ScopeKeyHash_WorkflowExecutionIdHash_WorkflowExecutionId",
                table: "elsa_runtime_workflow_run_health_state",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "WorkflowExecutionId" },
                unique: true);
        }
    }
}
