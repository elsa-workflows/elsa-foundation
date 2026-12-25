using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Migrations.Runtime.SqlServer
{
    /// <inheritdoc />
    public partial class FinalizeRuntimeTables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_elsa_runtime_post_commit_outbox_ScopeKeyHash_DeliverableAtUtcTicks_RecordedAtUtcTicks",
                table: "elsa_runtime_post_commit_outbox");

            migrationBuilder.DropIndex(
                name: "IX_elsa_runtime_post_commit_outbox_ScopeKeyHash_IntentKindHash_DeliverableAtUtcTicks_RecordedAtUtcTicks",
                table: "elsa_runtime_post_commit_outbox");

            migrationBuilder.DropIndex(
                name: "IX_elsa_runtime_post_commit_outbox_ScopeKeyHash_OutboxItemIdHash",
                table: "elsa_runtime_post_commit_outbox");

            migrationBuilder.DropIndex(
                name: "IX_elsa_runtime_post_commit_outbox_ScopeKeyHash_SourceKind",
                table: "elsa_runtime_post_commit_outbox");

            migrationBuilder.DropIndex(
                name: "IX_elsa_runtime_post_commit_outbox_ScopeKeyHash_TriggerIdHash_SourceKeyHash",
                table: "elsa_runtime_post_commit_outbox");

            migrationBuilder.DropIndex(
                name: "IX_elsa_runtime_post_commit_outbox_ScopeKeyHash_WorkflowExecutionIdHash_DeliverableAtUtcTicks_RecordedAtUtcTicks",
                table: "elsa_runtime_post_commit_outbox");

            migrationBuilder.DropPrimaryKey(
                name: "PK_UserTasks",
                table: "UserTasks");

            migrationBuilder.DropPrimaryKey(
                name: "PK_UserTaskForms",
                table: "UserTaskForms");

            migrationBuilder.DropPrimaryKey(
                name: "PK_RuntimeKernelExecutablePins",
                table: "RuntimeKernelExecutablePins");

            migrationBuilder.DropPrimaryKey(
                name: "PK_elsa_runtime_trigger_subscriptions",
                table: "elsa_runtime_trigger_subscriptions");

            migrationBuilder.DropPrimaryKey(
                name: "PK_elsa_runtime_trigger_mutations",
                table: "elsa_runtime_trigger_mutations");

            migrationBuilder.DropPrimaryKey(
                name: "PK_elsa_runtime_standalone_triggers",
                table: "elsa_runtime_standalone_triggers");

            migrationBuilder.DropPrimaryKey(
                name: "PK_elsa_runtime_ingress_reservations",
                table: "elsa_runtime_ingress_reservations");

            migrationBuilder.DropColumn(
                name: "ClaimDeliveredAtUtcTicks",
                table: "elsa_runtime_post_commit_outbox");

            migrationBuilder.DropColumn(
                name: "DeliverableAtUtcTicks",
                table: "elsa_runtime_post_commit_outbox");

            migrationBuilder.DropColumn(
                name: "IntentKind",
                table: "elsa_runtime_post_commit_outbox");

            migrationBuilder.DropColumn(
                name: "IntentKindHash",
                table: "elsa_runtime_post_commit_outbox");

            migrationBuilder.DropColumn(
                name: "OutboxItemIdHash",
                table: "elsa_runtime_post_commit_outbox");

            migrationBuilder.DropColumn(
                name: "SourceId",
                table: "elsa_runtime_post_commit_outbox");

            migrationBuilder.DropColumn(
                name: "SourceKeyHash",
                table: "elsa_runtime_post_commit_outbox");

            migrationBuilder.DropColumn(
                name: "SourceKind",
                table: "elsa_runtime_post_commit_outbox");

            migrationBuilder.DropColumn(
                name: "TriggerIdHash",
                table: "elsa_runtime_post_commit_outbox");

            migrationBuilder.DropColumn(
                name: "WorkflowExecutionId",
                table: "elsa_runtime_post_commit_outbox");

            migrationBuilder.DropColumn(
                name: "WorkflowExecutionIdHash",
                table: "elsa_runtime_post_commit_outbox");

            migrationBuilder.DropColumn(
                name: "WorkflowExecutionIdOrderKey",
                table: "elsa_runtime_post_commit_outbox");

            migrationBuilder.RenameTable(
                name: "UserTasks",
                newName: "elsa_runtime_user_task");

            migrationBuilder.RenameTable(
                name: "UserTaskForms",
                newName: "elsa_runtime_user_task_form");

            migrationBuilder.RenameTable(
                name: "RuntimeKernelExecutablePins",
                newName: "elsa_runtime_kernel_executable_pin");

            migrationBuilder.RenameTable(
                name: "elsa_runtime_trigger_subscriptions",
                newName: "elsa_runtime_trigger_subscription");

            migrationBuilder.RenameTable(
                name: "elsa_runtime_trigger_mutations",
                newName: "elsa_runtime_trigger_mutation");

            migrationBuilder.RenameTable(
                name: "elsa_runtime_standalone_triggers",
                newName: "elsa_runtime_standalone_trigger");

            migrationBuilder.RenameTable(
                name: "elsa_runtime_ingress_reservations",
                newName: "elsa_runtime_ingress_reservation");

            migrationBuilder.RenameIndex(
                name: "IX_UserTasks_ScopeHash_TaskId",
                table: "elsa_runtime_user_task",
                newName: "IX_elsa_runtime_user_task_ScopeHash_TaskId");

            migrationBuilder.RenameIndex(
                name: "IX_UserTasks_ScopeHash_Status_TaskId",
                table: "elsa_runtime_user_task",
                newName: "IX_elsa_runtime_user_task_ScopeHash_Status_TaskId");

            migrationBuilder.RenameIndex(
                name: "IX_UserTasks_ScopeHash_GroupHash_Status_TaskId",
                table: "elsa_runtime_user_task",
                newName: "IX_elsa_runtime_user_task_ScopeHash_GroupHash_Status_TaskId");

            migrationBuilder.RenameIndex(
                name: "IX_UserTasks_ScopeHash_ExecutionHash_Status",
                table: "elsa_runtime_user_task",
                newName: "IX_elsa_runtime_user_task_ScopeHash_ExecutionHash_Status");

            migrationBuilder.RenameIndex(
                name: "IX_UserTasks_ScopeHash_AssigneeHash_Status_TaskId",
                table: "elsa_runtime_user_task",
                newName: "IX_elsa_runtime_user_task_ScopeHash_AssigneeHash_Status_TaskId");

            migrationBuilder.RenameIndex(
                name: "IX_UserTasks_SchemaVersion",
                table: "elsa_runtime_user_task",
                newName: "IX_elsa_runtime_user_task_SchemaVersion");

            migrationBuilder.RenameIndex(
                name: "IX_UserTaskForms_ScopeHash_TenantHash_Id",
                table: "elsa_runtime_user_task_form",
                newName: "IX_elsa_runtime_user_task_form_ScopeHash_TenantHash_Id");

            migrationBuilder.RenameIndex(
                name: "IX_UserTaskForms_SchemaVersion",
                table: "elsa_runtime_user_task_form",
                newName: "IX_elsa_runtime_user_task_form_SchemaVersion");

            migrationBuilder.RenameIndex(
                name: "IX_RuntimeKernelExecutablePins_SchemaVersion",
                table: "elsa_runtime_kernel_executable_pin",
                newName: "IX_elsa_runtime_kernel_executable_pin_SchemaVersion");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_trigger_subscriptions_TriggerRowId_IsDeleted",
                table: "elsa_runtime_trigger_subscription",
                newName: "IX_elsa_runtime_trigger_subscription_TriggerRowId_IsDeleted");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_trigger_subscriptions_ScopeHash_TenantHash_DefinitionHash_IsDeleted_SubscriptionOrderKey",
                table: "elsa_runtime_trigger_subscription",
                newName: "IX_elsa_runtime_trigger_subscription_ScopeHash_TenantHash_DefinitionHash_IsDeleted_SubscriptionOrderKey");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_trigger_subscriptions_SchemaVersion",
                table: "elsa_runtime_trigger_subscription",
                newName: "IX_elsa_runtime_trigger_subscription_SchemaVersion");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_trigger_mutations_TriggerRowId",
                table: "elsa_runtime_trigger_mutation",
                newName: "IX_elsa_runtime_trigger_mutation_TriggerRowId");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_trigger_mutations_SchemaVersion",
                table: "elsa_runtime_trigger_mutation",
                newName: "IX_elsa_runtime_trigger_mutation_SchemaVersion");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_standalone_triggers_ScopeHash_TenantHash_DesiredState_TriggerOrderKey",
                table: "elsa_runtime_standalone_trigger",
                newName: "IX_elsa_runtime_standalone_trigger_ScopeHash_TenantHash_DesiredState_TriggerOrderKey");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_standalone_triggers_SchemaVersion",
                table: "elsa_runtime_standalone_trigger",
                newName: "IX_elsa_runtime_standalone_trigger_SchemaVersion");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_ingress_reservations_ScopeHash_StimulusTypeHash_StimulusHashHash",
                table: "elsa_runtime_ingress_reservation",
                newName: "IX_elsa_runtime_ingress_reservation_ScopeHash_StimulusTypeHash_StimulusHashHash");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_ingress_reservations_ScopeHash_OwnerKind_OwnerHash",
                table: "elsa_runtime_ingress_reservation",
                newName: "IX_elsa_runtime_ingress_reservation_ScopeHash_OwnerKind_OwnerHash");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_ingress_reservations_SchemaVersion",
                table: "elsa_runtime_ingress_reservation",
                newName: "IX_elsa_runtime_ingress_reservation_SchemaVersion");

            migrationBuilder.AddColumn<long>(
                name: "SavedAtUtcTicks",
                table: "elsa_runtime_workflow_executable_coordination",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "UnpublishedArtifactIdHash",
                table: "elsa_runtime_workflow_activation_slot",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "AcceptedAtUtcTicks",
                table: "elsa_runtime_authored_event_cohort",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "ArtifactIdHash",
                table: "elsa_runtime_kernel_executable_pin",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddPrimaryKey(
                name: "PK_elsa_runtime_user_task",
                table: "elsa_runtime_user_task",
                column: "Id");

            migrationBuilder.AddPrimaryKey(
                name: "PK_elsa_runtime_user_task_form",
                table: "elsa_runtime_user_task_form",
                column: "Id");

            migrationBuilder.AddPrimaryKey(
                name: "PK_elsa_runtime_kernel_executable_pin",
                table: "elsa_runtime_kernel_executable_pin",
                column: "Id");

            migrationBuilder.AddPrimaryKey(
                name: "PK_elsa_runtime_trigger_subscription",
                table: "elsa_runtime_trigger_subscription",
                column: "Id");

            migrationBuilder.AddPrimaryKey(
                name: "PK_elsa_runtime_trigger_mutation",
                table: "elsa_runtime_trigger_mutation",
                column: "Id");

            migrationBuilder.AddPrimaryKey(
                name: "PK_elsa_runtime_standalone_trigger",
                table: "elsa_runtime_standalone_trigger",
                column: "Id");

            migrationBuilder.AddPrimaryKey(
                name: "PK_elsa_runtime_ingress_reservation",
                table: "elsa_runtime_ingress_reservation",
                column: "Id");

            migrationBuilder.CreateTable(
                name: "elsa_runtime_workflow_executable_dependency",
                columns: table => new
                {
                    ScopeKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ParentArtifactIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ChildArtifactIdHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_workflow_executable_dependency", x => new { x.ScopeKeyHash, x.ParentArtifactIdHash, x.ChildArtifactIdHash });
                });

            migrationBuilder.CreateIndex(
                name: "IX_ActivationSlot_Unpublished",
                table: "elsa_runtime_workflow_activation_slot",
                columns: new[] { "ScopeKeyHash", "UnpublishedArtifactIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_PostCommitOutbox_Status",
                table: "elsa_runtime_post_commit_outbox",
                columns: new[] { "ScopeKeyHash", "Status", "RecordedAtUtcTicks" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_authored_event_cohort_AcceptedAtUtcTicks",
                table: "elsa_runtime_authored_event_cohort",
                column: "AcceptedAtUtcTicks");

            migrationBuilder.CreateIndex(
                name: "IX_KernelExecutablePin_Artifact",
                table: "elsa_runtime_kernel_executable_pin",
                columns: new[] { "ScopeKeyHash", "ArtifactIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_executable_dependency_SchemaVersion",
                table: "elsa_runtime_workflow_executable_dependency",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_workflow_executable_dependency_ScopeKeyHash_ChildArtifactIdHash",
                table: "elsa_runtime_workflow_executable_dependency",
                columns: new[] { "ScopeKeyHash", "ChildArtifactIdHash" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "elsa_runtime_workflow_executable_dependency");

            migrationBuilder.DropIndex(
                name: "IX_ActivationSlot_Unpublished",
                table: "elsa_runtime_workflow_activation_slot");

            migrationBuilder.DropIndex(
                name: "IX_PostCommitOutbox_Status",
                table: "elsa_runtime_post_commit_outbox");

            migrationBuilder.DropIndex(
                name: "IX_elsa_runtime_authored_event_cohort_AcceptedAtUtcTicks",
                table: "elsa_runtime_authored_event_cohort");

            migrationBuilder.DropPrimaryKey(
                name: "PK_elsa_runtime_user_task_form",
                table: "elsa_runtime_user_task_form");

            migrationBuilder.DropPrimaryKey(
                name: "PK_elsa_runtime_user_task",
                table: "elsa_runtime_user_task");

            migrationBuilder.DropPrimaryKey(
                name: "PK_elsa_runtime_trigger_subscription",
                table: "elsa_runtime_trigger_subscription");

            migrationBuilder.DropPrimaryKey(
                name: "PK_elsa_runtime_trigger_mutation",
                table: "elsa_runtime_trigger_mutation");

            migrationBuilder.DropPrimaryKey(
                name: "PK_elsa_runtime_standalone_trigger",
                table: "elsa_runtime_standalone_trigger");

            migrationBuilder.DropPrimaryKey(
                name: "PK_elsa_runtime_kernel_executable_pin",
                table: "elsa_runtime_kernel_executable_pin");

            migrationBuilder.DropIndex(
                name: "IX_KernelExecutablePin_Artifact",
                table: "elsa_runtime_kernel_executable_pin");

            migrationBuilder.DropPrimaryKey(
                name: "PK_elsa_runtime_ingress_reservation",
                table: "elsa_runtime_ingress_reservation");

            migrationBuilder.DropColumn(
                name: "SavedAtUtcTicks",
                table: "elsa_runtime_workflow_executable_coordination");

            migrationBuilder.DropColumn(
                name: "UnpublishedArtifactIdHash",
                table: "elsa_runtime_workflow_activation_slot");

            migrationBuilder.DropColumn(
                name: "AcceptedAtUtcTicks",
                table: "elsa_runtime_authored_event_cohort");

            migrationBuilder.DropColumn(
                name: "ArtifactIdHash",
                table: "elsa_runtime_kernel_executable_pin");

            migrationBuilder.RenameTable(
                name: "elsa_runtime_user_task_form",
                newName: "UserTaskForms");

            migrationBuilder.RenameTable(
                name: "elsa_runtime_user_task",
                newName: "UserTasks");

            migrationBuilder.RenameTable(
                name: "elsa_runtime_trigger_subscription",
                newName: "elsa_runtime_trigger_subscriptions");

            migrationBuilder.RenameTable(
                name: "elsa_runtime_trigger_mutation",
                newName: "elsa_runtime_trigger_mutations");

            migrationBuilder.RenameTable(
                name: "elsa_runtime_standalone_trigger",
                newName: "elsa_runtime_standalone_triggers");

            migrationBuilder.RenameTable(
                name: "elsa_runtime_kernel_executable_pin",
                newName: "RuntimeKernelExecutablePins");

            migrationBuilder.RenameTable(
                name: "elsa_runtime_ingress_reservation",
                newName: "elsa_runtime_ingress_reservations");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_user_task_form_ScopeHash_TenantHash_Id",
                table: "UserTaskForms",
                newName: "IX_UserTaskForms_ScopeHash_TenantHash_Id");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_user_task_form_SchemaVersion",
                table: "UserTaskForms",
                newName: "IX_UserTaskForms_SchemaVersion");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_user_task_ScopeHash_TaskId",
                table: "UserTasks",
                newName: "IX_UserTasks_ScopeHash_TaskId");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_user_task_ScopeHash_Status_TaskId",
                table: "UserTasks",
                newName: "IX_UserTasks_ScopeHash_Status_TaskId");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_user_task_ScopeHash_GroupHash_Status_TaskId",
                table: "UserTasks",
                newName: "IX_UserTasks_ScopeHash_GroupHash_Status_TaskId");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_user_task_ScopeHash_ExecutionHash_Status",
                table: "UserTasks",
                newName: "IX_UserTasks_ScopeHash_ExecutionHash_Status");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_user_task_ScopeHash_AssigneeHash_Status_TaskId",
                table: "UserTasks",
                newName: "IX_UserTasks_ScopeHash_AssigneeHash_Status_TaskId");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_user_task_SchemaVersion",
                table: "UserTasks",
                newName: "IX_UserTasks_SchemaVersion");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_trigger_subscription_TriggerRowId_IsDeleted",
                table: "elsa_runtime_trigger_subscriptions",
                newName: "IX_elsa_runtime_trigger_subscriptions_TriggerRowId_IsDeleted");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_trigger_subscription_ScopeHash_TenantHash_DefinitionHash_IsDeleted_SubscriptionOrderKey",
                table: "elsa_runtime_trigger_subscriptions",
                newName: "IX_elsa_runtime_trigger_subscriptions_ScopeHash_TenantHash_DefinitionHash_IsDeleted_SubscriptionOrderKey");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_trigger_subscription_SchemaVersion",
                table: "elsa_runtime_trigger_subscriptions",
                newName: "IX_elsa_runtime_trigger_subscriptions_SchemaVersion");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_trigger_mutation_TriggerRowId",
                table: "elsa_runtime_trigger_mutations",
                newName: "IX_elsa_runtime_trigger_mutations_TriggerRowId");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_trigger_mutation_SchemaVersion",
                table: "elsa_runtime_trigger_mutations",
                newName: "IX_elsa_runtime_trigger_mutations_SchemaVersion");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_standalone_trigger_ScopeHash_TenantHash_DesiredState_TriggerOrderKey",
                table: "elsa_runtime_standalone_triggers",
                newName: "IX_elsa_runtime_standalone_triggers_ScopeHash_TenantHash_DesiredState_TriggerOrderKey");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_standalone_trigger_SchemaVersion",
                table: "elsa_runtime_standalone_triggers",
                newName: "IX_elsa_runtime_standalone_triggers_SchemaVersion");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_kernel_executable_pin_SchemaVersion",
                table: "RuntimeKernelExecutablePins",
                newName: "IX_RuntimeKernelExecutablePins_SchemaVersion");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_ingress_reservation_ScopeHash_StimulusTypeHash_StimulusHashHash",
                table: "elsa_runtime_ingress_reservations",
                newName: "IX_elsa_runtime_ingress_reservations_ScopeHash_StimulusTypeHash_StimulusHashHash");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_ingress_reservation_ScopeHash_OwnerKind_OwnerHash",
                table: "elsa_runtime_ingress_reservations",
                newName: "IX_elsa_runtime_ingress_reservations_ScopeHash_OwnerKind_OwnerHash");

            migrationBuilder.RenameIndex(
                name: "IX_elsa_runtime_ingress_reservation_SchemaVersion",
                table: "elsa_runtime_ingress_reservations",
                newName: "IX_elsa_runtime_ingress_reservations_SchemaVersion");

            migrationBuilder.AddColumn<long>(
                name: "ClaimDeliveredAtUtcTicks",
                table: "elsa_runtime_post_commit_outbox",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "DeliverableAtUtcTicks",
                table: "elsa_runtime_post_commit_outbox",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "IntentKind",
                table: "elsa_runtime_post_commit_outbox",
                type: "nvarchar(230)",
                maxLength: 230,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "IntentKindHash",
                table: "elsa_runtime_post_commit_outbox",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "OutboxItemIdHash",
                table: "elsa_runtime_post_commit_outbox",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SourceId",
                table: "elsa_runtime_post_commit_outbox",
                type: "nvarchar(1024)",
                maxLength: 1024,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceKeyHash",
                table: "elsa_runtime_post_commit_outbox",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SourceKind",
                table: "elsa_runtime_post_commit_outbox",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TriggerIdHash",
                table: "elsa_runtime_post_commit_outbox",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WorkflowExecutionId",
                table: "elsa_runtime_post_commit_outbox",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WorkflowExecutionIdHash",
                table: "elsa_runtime_post_commit_outbox",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WorkflowExecutionIdOrderKey",
                table: "elsa_runtime_post_commit_outbox",
                type: "nvarchar(196)",
                maxLength: 196,
                nullable: true);

            migrationBuilder.AddPrimaryKey(
                name: "PK_UserTaskForms",
                table: "UserTaskForms",
                column: "Id");

            migrationBuilder.AddPrimaryKey(
                name: "PK_UserTasks",
                table: "UserTasks",
                column: "Id");

            migrationBuilder.AddPrimaryKey(
                name: "PK_elsa_runtime_trigger_subscriptions",
                table: "elsa_runtime_trigger_subscriptions",
                column: "Id");

            migrationBuilder.AddPrimaryKey(
                name: "PK_elsa_runtime_trigger_mutations",
                table: "elsa_runtime_trigger_mutations",
                column: "Id");

            migrationBuilder.AddPrimaryKey(
                name: "PK_elsa_runtime_standalone_triggers",
                table: "elsa_runtime_standalone_triggers",
                column: "Id");

            migrationBuilder.AddPrimaryKey(
                name: "PK_RuntimeKernelExecutablePins",
                table: "RuntimeKernelExecutablePins",
                column: "Id");

            migrationBuilder.AddPrimaryKey(
                name: "PK_elsa_runtime_ingress_reservations",
                table: "elsa_runtime_ingress_reservations",
                column: "Id");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_post_commit_outbox_ScopeKeyHash_DeliverableAtUtcTicks_RecordedAtUtcTicks",
                table: "elsa_runtime_post_commit_outbox",
                columns: new[] { "ScopeKeyHash", "DeliverableAtUtcTicks", "RecordedAtUtcTicks" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_post_commit_outbox_ScopeKeyHash_IntentKindHash_DeliverableAtUtcTicks_RecordedAtUtcTicks",
                table: "elsa_runtime_post_commit_outbox",
                columns: new[] { "ScopeKeyHash", "IntentKindHash", "DeliverableAtUtcTicks", "RecordedAtUtcTicks" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_post_commit_outbox_ScopeKeyHash_OutboxItemIdHash",
                table: "elsa_runtime_post_commit_outbox",
                columns: new[] { "ScopeKeyHash", "OutboxItemIdHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_post_commit_outbox_ScopeKeyHash_SourceKind",
                table: "elsa_runtime_post_commit_outbox",
                columns: new[] { "ScopeKeyHash", "SourceKind" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_post_commit_outbox_ScopeKeyHash_TriggerIdHash_SourceKeyHash",
                table: "elsa_runtime_post_commit_outbox",
                columns: new[] { "ScopeKeyHash", "TriggerIdHash", "SourceKeyHash" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_post_commit_outbox_ScopeKeyHash_WorkflowExecutionIdHash_DeliverableAtUtcTicks_RecordedAtUtcTicks",
                table: "elsa_runtime_post_commit_outbox",
                columns: new[] { "ScopeKeyHash", "WorkflowExecutionIdHash", "DeliverableAtUtcTicks", "RecordedAtUtcTicks" });
        }
    }
}
