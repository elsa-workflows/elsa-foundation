using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Migrations.ActorFoundation.Sqlite
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "__ElsaDatabaseIdentity_ElsaActorFoundation",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    DatabaseIdentity = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SchemaVersion = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK___ElsaDatabaseIdentity_ElsaActorFoundation", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "__ElsaSchemaFinalization_ElsaActorFoundation",
                columns: table => new
                {
                    Family = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    SchemaVersion = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    DatabaseIdentity = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    FinalizedVersion = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    IntentJson = table.Column<string>(type: "TEXT", nullable: true),
                    HoldsJson = table.Column<string>(type: "TEXT", nullable: false),
                    HistoryJson = table.Column<string>(type: "TEXT", nullable: false),
                    FinishJson = table.Column<string>(type: "TEXT", nullable: true),
                    FinishHistoryJson = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK___ElsaSchemaFinalization_ElsaActorFoundation", x => x.Family);
                });

            migrationBuilder.CreateTable(
                name: "Events",
                columns: table => new
                {
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    Id = table.Column<string>(type: "TEXT", nullable: false),
                    Payload = table.Column<string>(type: "TEXT", nullable: true),
                    KeepUntil = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Events", x => new { x.Key, x.Id });
                });

            migrationBuilder.CreateTable(
                name: "FoundationActorList",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    Reference = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    EndedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    Header = table.Column<string>(type: "TEXT", nullable: false),
                    Type = table.Column<string>(type: "TEXT", nullable: false),
                    Labels = table.Column<string>(type: "TEXT", nullable: false),
                    TerminalRevision = table.Column<long>(type: "INTEGER", nullable: true),
                    ParkAt = table.Column<long>(type: "INTEGER", nullable: true),
                    ParkFault = table.Column<string>(type: "TEXT", nullable: true),
                    ParkRevision = table.Column<long>(type: "INTEGER", nullable: true),
                    ParkResolution = table.Column<string>(type: "TEXT", nullable: true),
                    SortAt = table.Column<long>(type: "INTEGER", nullable: false),
                    DefinitionKey = table.Column<byte[]>(type: "BLOB", maxLength: 32, nullable: true),
                    CorrelationKey = table.Column<byte[]>(type: "BLOB", maxLength: 32, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationActorList", x => new { x.Tenant, x.Reference });
                });

            migrationBuilder.CreateTable(
                name: "FoundationEventStartSlots",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    Slot = table.Column<string>(type: "TEXT", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    Fingerprint = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationEventStartSlots", x => new { x.Tenant, x.Slot });
                    table.CheckConstraint("CK_FoundationEventStartSlots_Revision", "\"Revision\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "FoundationPagedEventStarts",
                columns: table => new
                {
                    Occurrence = table.Column<string>(type: "TEXT", nullable: false),
                    Slot = table.Column<string>(type: "TEXT", nullable: false),
                    Node = table.Column<string>(type: "TEXT", nullable: false),
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    Authority = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationPagedEventStarts", x => new { x.Occurrence, x.Slot, x.Node });
                    table.CheckConstraint("CK_FoundationPagedEventStarts_Revision", "\"Revision\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "FoundationPreparedWaitReceipts",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    Operation = table.Column<string>(type: "TEXT", nullable: false),
                    Request = table.Column<string>(type: "TEXT", nullable: false),
                    Cohort = table.Column<string>(type: "TEXT", nullable: false),
                    Count = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationPreparedWaitReceipts", x => new { x.Tenant, x.Operation });
                    table.CheckConstraint("CK_FoundationPreparedWaitReceipts_Cohort", "length(\"Cohort\") = 64");
                    table.CheckConstraint("CK_FoundationPreparedWaitReceipts_Count", "\"Count\" BETWEEN 0 AND 10000");
                    table.CheckConstraint("CK_FoundationPreparedWaitReceipts_Operation", "length(\"Operation\") = 64");
                    table.CheckConstraint("CK_FoundationPreparedWaitReceipts_Request", "length(\"Request\") = 64");
                });

            migrationBuilder.CreateTable(
                name: "FoundationPublicEventHorizons",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    Through = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationPublicEventHorizons", x => x.Tenant);
                    table.CheckConstraint("CK_FoundationPublicEventHorizons_Through", "\"Through\" >= 0");
                });

            migrationBuilder.CreateTable(
                name: "FoundationPublicEventPublications",
                columns: table => new
                {
                    Ordinal = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    Operation = table.Column<string>(type: "TEXT", nullable: false),
                    Incarnation = table.Column<string>(type: "TEXT", nullable: false),
                    Occurrence = table.Column<string>(type: "TEXT", nullable: false),
                    EventId = table.Column<string>(type: "TEXT", nullable: false),
                    Payload = table.Column<string>(type: "TEXT", nullable: true),
                    PayloadEscaped = table.Column<bool>(type: "INTEGER", nullable: false),
                    ReceiptUntil = table.Column<long>(type: "INTEGER", nullable: true),
                    KeepUntil = table.Column<long>(type: "INTEGER", nullable: true),
                    CleanupAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationPublicEventPublications", x => x.Ordinal);
                    table.UniqueConstraint("AK_FoundationPublicEventPublications_Occurrence", x => x.Occurrence);
                    table.CheckConstraint("CK_FoundationPublicEventPublications_Payload", "NOT \"PayloadEscaped\" OR \"Payload\" IS NOT NULL");
                });

            migrationBuilder.CreateTable(
                name: "FoundationPublicEventStarts",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    Wait = table.Column<string>(type: "TEXT", nullable: false),
                    Incarnation = table.Column<string>(type: "TEXT", nullable: false),
                    Start = table.Column<string>(type: "TEXT", nullable: false),
                    RetainFrom = table.Column<long>(type: "INTEGER", nullable: false),
                    CatchAfter = table.Column<long>(type: "INTEGER", nullable: false),
                    CatchThrough = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationPublicEventStarts", x => new { x.Tenant, x.Key, x.Wait });
                    table.CheckConstraint("CK_FoundationPublicEventStarts_CatchUp", "\"CatchAfter\" <= \"CatchThrough\"");
                });

            migrationBuilder.CreateTable(
                name: "FoundationRetentionPolicies",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    ActorType = table.Column<string>(type: "TEXT", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    FinishedTicks = table.Column<long>(type: "INTEGER", nullable: true),
                    CancelledTicks = table.Column<long>(type: "INTEGER", nullable: true),
                    FaultedTicks = table.Column<long>(type: "INTEGER", nullable: true),
                    Authentication = table.Column<byte[]>(type: "BLOB", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationRetentionPolicies", x => x.Tenant);
                    table.CheckConstraint("CK_FoundationRetentionPolicies_ActorType", "length(\"ActorType\") BETWEEN 1 AND 6146");
                    table.CheckConstraint("CK_FoundationRetentionPolicies_Authentication", "length(\"Authentication\") = 32");
                    table.CheckConstraint("CK_FoundationRetentionPolicies_CancelledTicks", "\"CancelledTicks\" >= 0");
                    table.CheckConstraint("CK_FoundationRetentionPolicies_FaultedTicks", "\"FaultedTicks\" >= 0");
                    table.CheckConstraint("CK_FoundationRetentionPolicies_FinishedTicks", "\"FinishedTicks\" >= 0");
                    table.CheckConstraint("CK_FoundationRetentionPolicies_Revision", "\"Revision\" > 0");
                    table.CheckConstraint("CK_FoundationRetentionPolicies_Tenant", "length(\"Tenant\") BETWEEN 1 AND 64 AND instr(\"Tenant\", char(0)) = 0 AND \"Tenant\" NOT GLOB '*[^a-z0-9-]*'");
                });

            migrationBuilder.CreateTable(
                name: "FoundationRootIssuer",
                columns: table => new
                {
                    Singleton = table.Column<bool>(type: "INTEGER", nullable: false),
                    Key = table.Column<byte[]>(type: "BLOB", nullable: false),
                    Partitions = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationRootIssuer", x => x.Singleton);
                    table.CheckConstraint("CK_FoundationRootIssuer_Partitions", "\"Partitions\" > 0");
                    table.CheckConstraint("CK_FoundationRootIssuer_Singleton", "\"Singleton\" = true");
                });

            migrationBuilder.CreateTable(
                name: "FoundationScheduleOwnerMode",
                columns: table => new
                {
                    Singleton = table.Column<int>(type: "INTEGER", nullable: false),
                    ScheduleActor = table.Column<string>(type: "TEXT", nullable: true),
                    WorkerTenant = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationScheduleOwnerMode", x => x.Singleton);
                    table.CheckConstraint("CK_FoundationScheduleOwnerMode_Singleton", "\"Singleton\" = 1");
                });

            migrationBuilder.CreateTable(
                name: "FoundationWorkerAssignments",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    Partition = table.Column<int>(type: "INTEGER", nullable: false),
                    Actor = table.Column<string>(type: "TEXT", nullable: false),
                    Creation = table.Column<long>(type: "INTEGER", nullable: false),
                    Generation = table.Column<long>(type: "INTEGER", nullable: false),
                    JobKey = table.Column<string>(type: "TEXT", nullable: false),
                    Deadline = table.Column<long>(type: "INTEGER", nullable: false),
                    OriginPartition = table.Column<int>(type: "INTEGER", nullable: false),
                    OriginActor = table.Column<string>(type: "TEXT", nullable: false),
                    OriginCreation = table.Column<long>(type: "INTEGER", nullable: false),
                    Slot = table.Column<int>(type: "INTEGER", nullable: true),
                    Worker = table.Column<string>(type: "TEXT", nullable: true),
                    Attempt = table.Column<string>(type: "TEXT", nullable: true),
                    LeaseUntil = table.Column<long>(type: "INTEGER", nullable: true),
                    AttemptNumber = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    EnteredAt = table.Column<long>(type: "INTEGER", nullable: true),
                    ReceiptUntil = table.Column<long>(type: "INTEGER", nullable: true),
                    ReceiptResult = table.Column<byte[]>(type: "BLOB", nullable: true),
                    PendingResult = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationWorkerAssignments", x => new { x.Tenant, x.Partition, x.Actor, x.Creation, x.Generation });
                    table.CheckConstraint("CK_FoundationWorkerAssignments_Assignment", "(\"ReceiptUntil\" IS NULL AND \"ReceiptResult\" IS NULL AND\n  ((\"Slot\" IS NULL AND \"Worker\" IS NULL AND \"Attempt\" IS NULL AND \"LeaseUntil\" IS NULL AND \"EnteredAt\" IS NULL) OR\n   (\"Slot\" IS NOT NULL AND \"Worker\" IS NOT NULL AND \"Attempt\" IS NOT NULL AND \"LeaseUntil\" IS NOT NULL AND \"AttemptNumber\" > 0))) OR\n(\"ReceiptUntil\" IS NOT NULL AND length(\"ReceiptResult\") = 32 AND \"ReceiptResult\" IS NOT NULL AND \"Slot\" IS NULL AND\n  \"Worker\" IS NOT NULL AND \"Attempt\" IS NOT NULL AND \"LeaseUntil\" IS NULL AND \"EnteredAt\" IS NOT NULL AND \"AttemptNumber\" > 0)");
                    table.CheckConstraint("CK_FoundationWorkerAssignments_Creation", "\"Creation\" > 0 AND \"OriginCreation\" > 0");
                    table.CheckConstraint("CK_FoundationWorkerAssignments_Deadline", "\"Deadline\" > 0");
                    table.CheckConstraint("CK_FoundationWorkerAssignments_Generation", "\"Generation\" >= 0 AND \"AttemptNumber\" >= 0");
                    table.CheckConstraint("CK_FoundationWorkerAssignments_Pending", "\"PendingResult\" IS NULL OR (\"ReceiptUntil\" IS NULL AND \"Slot\" IS NOT NULL AND \"EnteredAt\" IS NOT NULL)");
                    table.CheckConstraint("CK_FoundationWorkerAssignments_Slot", "\"Slot\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "Journal",
                columns: table => new
                {
                    Partition = table.Column<int>(type: "INTEGER", nullable: false),
                    Position = table.Column<long>(type: "INTEGER", nullable: false),
                    Instance = table.Column<string>(type: "TEXT", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    Entries = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Journal", x => new { x.Partition, x.Position });
                });

            migrationBuilder.CreateTable(
                name: "KernelStoreVersions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    StoreSchema = table.Column<int>(type: "INTEGER", nullable: false),
                    MessageProtocol = table.Column<int>(type: "INTEGER", nullable: false),
                    JournalCodec = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KernelStoreVersions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Messages",
                columns: table => new
                {
                    InboxScope = table.Column<long>(type: "INTEGER", nullable: false),
                    Id = table.Column<string>(type: "TEXT", nullable: false),
                    JobGeneration = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 0L),
                    EventMatch = table.Column<byte[]>(type: "BLOB", nullable: true),
                    Seq = table.Column<long>(type: "INTEGER", nullable: false),
                    Partition = table.Column<int>(type: "INTEGER", nullable: false),
                    Target = table.Column<string>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    Payload = table.Column<string>(type: "TEXT", nullable: true),
                    Sender = table.Column<string>(type: "TEXT", nullable: true),
                    Start = table.Column<string>(type: "TEXT", nullable: true),
                    Due = table.Column<long>(type: "INTEGER", nullable: false),
                    Seen = table.Column<long>(type: "INTEGER", nullable: false),
                    Attempts = table.Column<int>(type: "INTEGER", nullable: false),
                    Trial = table.Column<long>(type: "INTEGER", nullable: false),
                    KeepUntil = table.Column<long>(type: "INTEGER", nullable: true),
                    Done = table.Column<bool>(type: "INTEGER", nullable: false),
                    ReplyTo = table.Column<string>(type: "TEXT", nullable: true),
                    FoundationKeptBy = table.Column<short>(type: "INTEGER", nullable: true),
                    FoundationReleasedBy = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Messages", x => new { x.Id, x.InboxScope });
                    table.CheckConstraint("CK_Messages_KeptBy", "\"FoundationKeptBy\" IS NULL OR (\"FoundationKeptBy\" IN (0, 1) AND \"Done\")");
                    table.CheckConstraint("CK_Messages_ReleasedBy", "\"FoundationReleasedBy\" IS NULL OR (\"FoundationReleasedBy\" > 0 AND \"InboxScope\" IN (-4, -5))");
                });

            migrationBuilder.CreateTable(
                name: "Nodes",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", nullable: false),
                    ReadableStoreSchema = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    ReadableMessageProtocol = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    ReadableJournalCodec = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    SeenAt = table.Column<long>(type: "INTEGER", nullable: false),
                    LeaseUntil = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 0L)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Nodes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Partitions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    Owner = table.Column<string>(type: "TEXT", nullable: true),
                    Epoch = table.Column<long>(type: "INTEGER", nullable: false),
                    WindowStart = table.Column<long>(type: "INTEGER", nullable: true),
                    WindowEnd = table.Column<long>(type: "INTEGER", nullable: true),
                    Position = table.Column<long>(type: "INTEGER", nullable: false),
                    Died = table.Column<bool>(type: "INTEGER", nullable: false),
                    Backlog = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Partitions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Projections",
                columns: table => new
                {
                    Partition = table.Column<int>(type: "INTEGER", nullable: false),
                    Position = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Projections", x => x.Partition);
                });

            migrationBuilder.CreateTable(
                name: "Subscriptions",
                columns: table => new
                {
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    Instance = table.Column<string>(type: "TEXT", nullable: false),
                    Wait = table.Column<string>(type: "TEXT", nullable: false),
                    Partition = table.Column<int>(type: "INTEGER", nullable: false),
                    Start = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Subscriptions", x => new { x.Key, x.Instance, x.Wait });
                });

            migrationBuilder.CreateTable(
                name: "Views",
                columns: table => new
                {
                    Instance = table.Column<string>(type: "TEXT", nullable: false),
                    Partition = table.Column<int>(type: "INTEGER", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    Commits = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Views", x => x.Instance);
                });

            migrationBuilder.CreateTable(
                name: "FoundationWorkflowHistory",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    Reference = table.Column<string>(type: "TEXT", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationWorkflowHistory", x => new { x.Tenant, x.Reference });
                    table.CheckConstraint("CK_FoundationWorkflowHistory_Revision", "\"Revision\" > 0");
                    table.ForeignKey(
                        name: "FK_FoundationWorkflowHistory_FoundationActorList_Tenant_Reference",
                        columns: x => new { x.Tenant, x.Reference },
                        principalTable: "FoundationActorList",
                        principalColumns: new[] { "Tenant", "Reference" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FoundationEventStartRegistrations",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    Slot = table.Column<string>(type: "TEXT", nullable: false),
                    Node = table.Column<string>(type: "TEXT", nullable: false),
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    Authority = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationEventStartRegistrations", x => new { x.Tenant, x.Slot, x.Node });
                    table.ForeignKey(
                        name: "FK_FoundationEventStartRegistrations_FoundationEventStartSlots_Tenant_Slot",
                        columns: x => new { x.Tenant, x.Slot },
                        principalTable: "FoundationEventStartSlots",
                        principalColumns: new[] { "Tenant", "Slot" });
                });

            migrationBuilder.CreateTable(
                name: "FoundationPublicEventDispatch",
                columns: table => new
                {
                    Occurrence = table.Column<string>(type: "TEXT", nullable: false),
                    Ticket = table.Column<string>(type: "TEXT", nullable: false),
                    Target = table.Column<string>(type: "TEXT", nullable: false),
                    Partition = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    LiveThroughInstance = table.Column<string>(type: "TEXT", nullable: true),
                    LiveThroughWait = table.Column<string>(type: "TEXT", nullable: true),
                    LiveComplete = table.Column<bool>(type: "INTEGER", nullable: false),
                    StartThrough = table.Column<string>(type: "TEXT", nullable: true),
                    StartsComplete = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationPublicEventDispatch", x => x.Occurrence);
                    table.CheckConstraint("CK_FoundationPublicEventDispatch_LiveThrough", "(\"LiveThroughInstance\" IS NULL) = (\"LiveThroughWait\" IS NULL)");
                    table.CheckConstraint("CK_FoundationPublicEventDispatch_Order", "\"LiveComplete\" OR (\"StartThrough\" IS NULL AND NOT \"StartsComplete\")");
                    table.CheckConstraint("CK_FoundationPublicEventDispatch_Partition", "\"Partition\" >= 0");
                    table.CheckConstraint("CK_FoundationPublicEventDispatch_Status", "\"Status\" IN (0, 1, 2)");
                    table.ForeignKey(
                        name: "FK_FoundationPublicEventDispatch_FoundationPublicEventPublications_Occurrence",
                        column: x => x.Occurrence,
                        principalTable: "FoundationPublicEventPublications",
                        principalColumn: "Occurrence",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FoundationPublicEventLiveReceipts",
                columns: table => new
                {
                    Occurrence = table.Column<string>(type: "TEXT", nullable: false),
                    Delivery = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationPublicEventLiveReceipts", x => new { x.Occurrence, x.Delivery });
                    table.ForeignKey(
                        name: "FK_FoundationPublicEventLiveReceipts_FoundationPublicEventPublications_Occurrence",
                        column: x => x.Occurrence,
                        principalTable: "FoundationPublicEventPublications",
                        principalColumn: "Occurrence",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FoundationAuthoredStandaloneEventHost",
                columns: table => new
                {
                    Singleton = table.Column<bool>(type: "INTEGER", nullable: false),
                    Tenant = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationAuthoredStandaloneEventHost", x => x.Singleton);
                    table.CheckConstraint("CK_FoundationAuthoredStandaloneEventHost_Singleton", "\"Singleton\" = true");
                    table.CheckConstraint("CK_FoundationAuthoredStandaloneEventHost_Tenant", "length(\"Tenant\") BETWEEN 1 AND 64");
                    table.ForeignKey(
                        name: "FK_FoundationAuthoredStandaloneEventHost_FoundationRootIssuer_Singleton",
                        column: x => x.Singleton,
                        principalTable: "FoundationRootIssuer",
                        principalColumn: "Singleton");
                });

            migrationBuilder.CreateTable(
                name: "FoundationPublicEventHost",
                columns: table => new
                {
                    Singleton = table.Column<bool>(type: "INTEGER", nullable: false),
                    ActorType = table.Column<string>(type: "TEXT", nullable: false),
                    ProtectsStarts = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationPublicEventHost", x => x.Singleton);
                    table.CheckConstraint("CK_FoundationPublicEventHost_Singleton", "\"Singleton\" = true");
                    table.ForeignKey(
                        name: "FK_FoundationPublicEventHost_FoundationRootIssuer_Singleton",
                        column: x => x.Singleton,
                        principalTable: "FoundationRootIssuer",
                        principalColumn: "Singleton");
                });

            migrationBuilder.CreateTable(
                name: "FoundationSequencedJournal",
                columns: table => new
                {
                    Partition = table.Column<int>(type: "INTEGER", nullable: false),
                    Actor = table.Column<string>(type: "TEXT", nullable: false),
                    LastSequence = table.Column<long>(type: "INTEGER", nullable: false),
                    Position = table.Column<long>(type: "INTEGER", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    FirstSequence = table.Column<long>(type: "INTEGER", nullable: false),
                    EntryBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    RecordedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationSequencedJournal", x => new { x.Partition, x.Actor, x.LastSequence });
                    table.UniqueConstraint("AK_FoundationSequencedJournal_Partition_Position", x => new { x.Partition, x.Position });
                    table.CheckConstraint("CK_FoundationSequencedJournal_EntryBytes", "\"EntryBytes\" > 0");
                    table.CheckConstraint("CK_FoundationSequencedJournal_FirstSequence", "\"FirstSequence\" > 0");
                    table.CheckConstraint("CK_FoundationSequencedJournal_LastSequence", "\"LastSequence\" BETWEEN \"FirstSequence\" AND 9007199254740991 AND \"LastSequence\" - \"FirstSequence\" < 2147483647");
                    table.CheckConstraint("CK_FoundationSequencedJournal_Revision", "\"Revision\" > 0");
                    table.ForeignKey(
                        name: "FK_FoundationSequencedJournal_Journal_Partition_Position",
                        columns: x => new { x.Partition, x.Position },
                        principalTable: "Journal",
                        principalColumns: new[] { "Partition", "Position" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FoundationProtectedTimedJobs",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", nullable: false),
                    InboxScope = table.Column<long>(type: "INTEGER", nullable: false),
                    Actor = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationProtectedTimedJobs", x => new { x.Id, x.InboxScope });
                    table.ForeignKey(
                        name: "FK_FoundationProtectedTimedJobs_Messages_Id_InboxScope",
                        columns: x => new { x.Id, x.InboxScope },
                        principalTable: "Messages",
                        principalColumns: new[] { "Id", "InboxScope" });
                });

            migrationBuilder.CreateTable(
                name: "FoundationPreparedRootStarts",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "TEXT", nullable: false),
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    Actor = table.Column<string>(type: "TEXT", nullable: false),
                    Partition = table.Column<int>(type: "INTEGER", nullable: false),
                    Operation = table.Column<string>(type: "TEXT", nullable: false),
                    Fingerprint = table.Column<string>(type: "TEXT", nullable: false),
                    Executable = table.Column<string>(type: "TEXT", nullable: true),
                    Deadline = table.Column<long>(type: "INTEGER", nullable: false),
                    FirstRevision = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationPreparedRootStarts", x => x.Reference);
                    table.CheckConstraint("CK_FoundationPreparedRootStarts_Deadline", "\"Deadline\" > 0");
                    table.CheckConstraint("CK_FoundationPreparedRootStarts_Fingerprint", "length(\"Fingerprint\") = 67");
                    table.CheckConstraint("CK_FoundationPreparedRootStarts_FirstRevision", "\"FirstRevision\" > 0");
                    table.CheckConstraint("CK_FoundationPreparedRootStarts_Operation", "length(\"Operation\") = 64");
                    table.CheckConstraint("CK_FoundationPreparedRootStarts_Reference", "length(\"Reference\") = 64");
                    table.ForeignKey(
                        name: "FK_FoundationPreparedRootStarts_Partitions_Partition",
                        column: x => x.Partition,
                        principalTable: "Partitions",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "FoundationRootBirths",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "TEXT", nullable: false),
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    Actor = table.Column<string>(type: "TEXT", nullable: false),
                    Partition = table.Column<int>(type: "INTEGER", nullable: false),
                    Creation = table.Column<long>(type: "INTEGER", nullable: false),
                    Creator = table.Column<string>(type: "TEXT", nullable: false),
                    FirstRevision = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 1L),
                    Fingerprint = table.Column<string>(type: "TEXT", nullable: false),
                    Executable = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationRootBirths", x => x.Reference);
                    table.CheckConstraint("CK_FoundationRootBirths_FirstRevision", "\"FirstRevision\" > 0");
                    table.CheckConstraint("CK_FoundationRootBirths_Tenant", "length(\"Tenant\") BETWEEN 1 AND 64 AND instr(\"Tenant\", char(0)) = 0 AND \"Tenant\" NOT GLOB '*[^a-z0-9-]*'");
                    table.ForeignKey(
                        name: "FK_FoundationRootBirths_Partitions_Partition",
                        column: x => x.Partition,
                        principalTable: "Partitions",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "FoundationPublicEventLiveWaits",
                columns: table => new
                {
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    Instance = table.Column<string>(type: "TEXT", nullable: false),
                    Wait = table.Column<string>(type: "TEXT", nullable: false),
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    Registration = table.Column<string>(type: "TEXT", nullable: false),
                    RetainFrom = table.Column<long>(type: "INTEGER", nullable: false),
                    CatchAfter = table.Column<long>(type: "INTEGER", nullable: false),
                    CatchThrough = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationPublicEventLiveWaits", x => new { x.Key, x.Instance, x.Wait });
                    table.CheckConstraint("CK_FoundationPublicEventLiveWaits_CatchUp", "\"CatchAfter\" <= \"CatchThrough\"");
                    table.ForeignKey(
                        name: "FK_FoundationPublicEventLiveWaits_Subscriptions_Key_Instance_Wait",
                        columns: x => new { x.Key, x.Instance, x.Wait },
                        principalTable: "Subscriptions",
                        principalColumns: new[] { "Key", "Instance", "Wait" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FoundationAssignmentOccurrences",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    Reference = table.Column<string>(type: "TEXT", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    Ordinal = table.Column<int>(type: "INTEGER", nullable: false),
                    Declaration = table.Column<string>(type: "TEXT", nullable: false),
                    ActivityExecution = table.Column<string>(type: "TEXT", nullable: false),
                    RecordedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    Disposition = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationAssignmentOccurrences", x => new { x.Tenant, x.Reference, x.Revision, x.Ordinal });
                    table.CheckConstraint("CK_FoundationAssignmentOccurrences_Disposition", "\"Disposition\" BETWEEN 0 AND 3");
                    table.CheckConstraint("CK_FoundationAssignmentOccurrences_Ordinal", "\"Ordinal\" > 0");
                    table.CheckConstraint("CK_FoundationAssignmentOccurrences_Revision", "\"Revision\" > 0");
                    table.ForeignKey(
                        name: "FK_FoundationAssignmentOccurrences_FoundationWorkflowHistory_Tenant_Reference",
                        columns: x => new { x.Tenant, x.Reference },
                        principalTable: "FoundationWorkflowHistory",
                        principalColumns: new[] { "Tenant", "Reference" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FoundationWorkflowTerminalOutputs",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    Reference = table.Column<string>(type: "TEXT", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    CapturedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    Names = table.Column<string>(type: "TEXT", nullable: false),
                    Output = table.Column<byte[]>(type: "BLOB", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationWorkflowTerminalOutputs", x => new { x.Tenant, x.Reference });
                    table.CheckConstraint("CK_FoundationWorkflowTerminalOutputs_Names", "octet_length(\"Names\") <= 16752640");
                    table.CheckConstraint("CK_FoundationWorkflowTerminalOutputs_Output", "octet_length(\"Output\") <= 16752640");
                    table.CheckConstraint("CK_FoundationWorkflowTerminalOutputs_Revision", "\"Revision\" > 0");
                    table.ForeignKey(
                        name: "FK_FoundationWorkflowTerminalOutputs_FoundationWorkflowHistory_Tenant_Reference",
                        columns: x => new { x.Tenant, x.Reference },
                        principalTable: "FoundationWorkflowHistory",
                        principalColumns: new[] { "Tenant", "Reference" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FoundationJournalPlayback",
                columns: table => new
                {
                    Partition = table.Column<int>(type: "INTEGER", nullable: false),
                    Actor = table.Column<string>(type: "TEXT", nullable: false),
                    Activity = table.Column<string>(type: "TEXT", nullable: false),
                    Position = table.Column<long>(type: "INTEGER", nullable: false),
                    Ordinal = table.Column<long>(type: "INTEGER", nullable: false),
                    Sequence = table.Column<long>(type: "INTEGER", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    CommitOrdinal = table.Column<int>(type: "INTEGER", nullable: false),
                    Observation = table.Column<string>(type: "TEXT", nullable: false),
                    RecordedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    Parent = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationJournalPlayback", x => new { x.Partition, x.Actor, x.Activity });
                    table.CheckConstraint("CK_FoundationJournalPlayback_CommitOrdinal", "\"CommitOrdinal\" >= 0");
                    table.CheckConstraint("CK_FoundationJournalPlayback_Ordinal", "\"Ordinal\" >= 0");
                    table.CheckConstraint("CK_FoundationJournalPlayback_Revision", "\"Revision\" > 0");
                    table.CheckConstraint("CK_FoundationJournalPlayback_Sequence", "\"Sequence\" > 0");
                    table.ForeignKey(
                        name: "FK_FoundationJournalPlayback_FoundationSequencedJournal_Partition_Position",
                        columns: x => new { x.Partition, x.Position },
                        principalTable: "FoundationSequencedJournal",
                        principalColumns: new[] { "Partition", "Position" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FoundationJournalPlaybackInvalid",
                columns: table => new
                {
                    Partition = table.Column<int>(type: "INTEGER", nullable: false),
                    Actor = table.Column<string>(type: "TEXT", nullable: false),
                    Sequence = table.Column<long>(type: "INTEGER", nullable: false),
                    Position = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationJournalPlaybackInvalid", x => new { x.Partition, x.Actor, x.Sequence });
                    table.CheckConstraint("CK_FoundationJournalPlaybackInvalid_Sequence", "\"Sequence\" > 0");
                    table.ForeignKey(
                        name: "FK_FoundationJournalPlaybackInvalid_FoundationSequencedJournal_Partition_Position",
                        columns: x => new { x.Partition, x.Position },
                        principalTable: "FoundationSequencedJournal",
                        principalColumns: new[] { "Partition", "Position" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FoundationAuthoredStandaloneEventTransfers",
                columns: table => new
                {
                    Occurrence = table.Column<string>(type: "TEXT", nullable: false),
                    Publisher = table.Column<string>(type: "TEXT", nullable: false),
                    Partition = table.Column<int>(type: "INTEGER", nullable: false),
                    EventName = table.Column<string>(type: "TEXT", nullable: false),
                    Payload = table.Column<string>(type: "TEXT", nullable: true),
                    PayloadEscaped = table.Column<bool>(type: "INTEGER", nullable: false),
                    CommittedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    Fingerprint = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationAuthoredStandaloneEventTransfers", x => x.Occurrence);
                    table.CheckConstraint("CK_FoundationAuthoredStandaloneEventTransfers_CommittedAt", "\"CommittedAt\" > 0");
                    table.CheckConstraint("CK_FoundationAuthoredStandaloneEventTransfers_EventName", "octet_length(\"EventName\") BETWEEN 1 AND 1024");
                    table.CheckConstraint("CK_FoundationAuthoredStandaloneEventTransfers_Fingerprint", "length(\"Fingerprint\") = 64");
                    table.CheckConstraint("CK_FoundationAuthoredStandaloneEventTransfers_Occurrence", "length(\"Occurrence\") = 64");
                    table.CheckConstraint("CK_FoundationAuthoredStandaloneEventTransfers_Partition", "\"Partition\" >= 0");
                    table.CheckConstraint("CK_FoundationAuthoredStandaloneEventTransfers_Payload", "octet_length(\"Payload\") <= 16621568");
                    table.CheckConstraint("CK_FoundationAuthoredStandaloneEventTransfers_PayloadEscaped", "\"PayloadEscaped\" IN (false, true) AND (NOT \"PayloadEscaped\" OR \"Payload\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_FoundationAuthoredStandaloneEventTransfers_FoundationRootBirths_Publisher",
                        column: x => x.Publisher,
                        principalTable: "FoundationRootBirths",
                        principalColumn: "Reference");
                });

            migrationBuilder.CreateTable(
                name: "FoundationDirectReceipts",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "TEXT", nullable: false),
                    Operation = table.Column<string>(type: "TEXT", nullable: false),
                    Until = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationDirectReceipts", x => new { x.Reference, x.Operation });
                    table.ForeignKey(
                        name: "FK_FoundationDirectReceipts_FoundationRootBirths_Reference",
                        column: x => x.Reference,
                        principalTable: "FoundationRootBirths",
                        principalColumn: "Reference");
                });

            migrationBuilder.CreateTable(
                name: "FoundationEventStartTargets",
                columns: table => new
                {
                    Ordinal = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    Id = table.Column<string>(type: "TEXT", nullable: false),
                    Slot = table.Column<string>(type: "TEXT", nullable: false),
                    Node = table.Column<string>(type: "TEXT", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    EventId = table.Column<string>(type: "TEXT", nullable: false),
                    Authority = table.Column<string>(type: "TEXT", nullable: true),
                    Payload = table.Column<string>(type: "TEXT", nullable: true),
                    Reference = table.Column<string>(type: "TEXT", nullable: true),
                    Intent = table.Column<string>(type: "TEXT", nullable: true),
                    BirthFingerprint = table.Column<string>(type: "TEXT", nullable: true),
                    ReceiptUntil = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationEventStartTargets", x => x.Ordinal);
                    table.CheckConstraint("CK_FoundationEventStartTargets_Ordinal", "\"Ordinal\" > 0");
                    table.CheckConstraint("CK_FoundationEventStartTargets_ReceiptUntil", "\"ReceiptUntil\" >= 0");
                    table.CheckConstraint("CK_FoundationEventStartTargets_Revision", "\"Revision\" > 0");
                    table.CheckConstraint("CK_FoundationEventStartTargets_State", "(\"Reference\" IS NULL AND \"Authority\" IS NOT NULL AND \"Intent\" IS NULL AND \"BirthFingerprint\" IS NULL) OR (\"Reference\" IS NOT NULL AND \"Authority\" IS NULL AND \"Payload\" IS NULL AND \"Intent\" IS NOT NULL AND \"BirthFingerprint\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_FoundationEventStartTargets_FoundationRootBirths_Reference",
                        column: x => x.Reference,
                        principalTable: "FoundationRootBirths",
                        principalColumn: "Reference");
                });

            migrationBuilder.CreateTable(
                name: "FoundationKeyBindings",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    KeyDigest = table.Column<string>(type: "TEXT", nullable: false),
                    KeyBytes = table.Column<byte[]>(type: "BLOB", nullable: false),
                    Actor = table.Column<string>(type: "TEXT", nullable: false),
                    Partition = table.Column<int>(type: "INTEGER", nullable: false),
                    Generation = table.Column<long>(type: "INTEGER", nullable: false),
                    Reference = table.Column<string>(type: "TEXT", nullable: false),
                    ReuseAfter = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationKeyBindings", x => new { x.Tenant, x.KeyDigest });
                    table.UniqueConstraint("AK_FoundationKeyBindings_Actor", x => x.Actor);
                    table.CheckConstraint("CK_FoundationKeyBindings_Generation", "\"Generation\" > 0");
                    table.ForeignKey(
                        name: "FK_FoundationKeyBindings_FoundationRootBirths_Reference",
                        column: x => x.Reference,
                        principalTable: "FoundationRootBirths",
                        principalColumn: "Reference");
                    table.ForeignKey(
                        name: "FK_FoundationKeyBindings_Partitions_Partition",
                        column: x => x.Partition,
                        principalTable: "Partitions",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "FoundationOperatorReceipts",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    Operation = table.Column<string>(type: "TEXT", nullable: false),
                    Reference = table.Column<string>(type: "TEXT", nullable: false),
                    Until = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationOperatorReceipts", x => new { x.Tenant, x.Operation });
                    table.ForeignKey(
                        name: "FK_FoundationOperatorReceipts_FoundationRootBirths_Reference",
                        column: x => x.Reference,
                        principalTable: "FoundationRootBirths",
                        principalColumn: "Reference");
                });

            migrationBuilder.CreateTable(
                name: "FoundationParkSkippedEvents",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "TEXT", nullable: false),
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    Wait = table.Column<string>(type: "TEXT", nullable: false),
                    Event = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationParkSkippedEvents", x => new { x.Reference, x.Key, x.Wait, x.Event });
                    table.ForeignKey(
                        name: "FK_FoundationParkSkippedEvents_FoundationRootBirths_Reference",
                        column: x => x.Reference,
                        principalTable: "FoundationRootBirths",
                        principalColumn: "Reference");
                });

            migrationBuilder.CreateTable(
                name: "FoundationPublicEventTargets",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    Publication = table.Column<string>(type: "TEXT", nullable: false),
                    Registration = table.Column<string>(type: "TEXT", nullable: false),
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    Wait = table.Column<string>(type: "TEXT", nullable: false),
                    EventId = table.Column<string>(type: "TEXT", nullable: false),
                    Start = table.Column<string>(type: "TEXT", nullable: false),
                    Payload = table.Column<string>(type: "TEXT", nullable: true),
                    PayloadEscaped = table.Column<bool>(type: "INTEGER", nullable: false),
                    Reference = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationPublicEventTargets", x => new { x.Tenant, x.Publication, x.Registration });
                    table.CheckConstraint("CK_FoundationPublicEventTargets_Payload", "NOT \"PayloadEscaped\" OR \"Payload\" IS NOT NULL");
                    table.ForeignKey(
                        name: "FK_FoundationPublicEventTargets_FoundationRootBirths_Reference",
                        column: x => x.Reference,
                        principalTable: "FoundationRootBirths",
                        principalColumn: "Reference");
                });

            migrationBuilder.CreateTable(
                name: "FoundationRootChildCascades",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "TEXT", nullable: false),
                    Jobs = table.Column<string>(type: "TEXT", nullable: true),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    Cursor = table.Column<int>(type: "INTEGER", nullable: false),
                    Children = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationRootChildCascades", x => x.Reference);
                    table.CheckConstraint("CK_FoundationRootChildCascades_Children", "json_valid(\"Children\") AND json_type(\"Children\") = 'array' AND\n\"Cursor\" < json_array_length(\"Children\") + coalesce(json_array_length(\"Jobs\", '$.Entries'), 0)");
                    table.CheckConstraint("CK_FoundationRootChildCascades_Cursor", "\"Cursor\" > 0");
                    table.CheckConstraint("CK_FoundationRootChildCascades_Jobs", "\"Jobs\" IS NULL OR json_valid(\"Jobs\") AND coalesce(json_array_length(\"Jobs\", '$.Entries') > 0, false)");
                    table.CheckConstraint("CK_FoundationRootChildCascades_Revision", "\"Revision\" > 0");
                    table.ForeignKey(
                        name: "FK_FoundationRootChildCascades_FoundationRootBirths_Reference",
                        column: x => x.Reference,
                        principalTable: "FoundationRootBirths",
                        principalColumn: "Reference");
                });

            migrationBuilder.CreateTable(
                name: "FoundationRootReceipts",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    Operation = table.Column<string>(type: "TEXT", nullable: false),
                    Reference = table.Column<string>(type: "TEXT", nullable: false),
                    Until = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationRootReceipts", x => new { x.Tenant, x.Operation });
                    table.ForeignKey(
                        name: "FK_FoundationRootReceipts_FoundationRootBirths_Reference",
                        column: x => x.Reference,
                        principalTable: "FoundationRootBirths",
                        principalColumn: "Reference");
                });

            migrationBuilder.CreateTable(
                name: "FoundationRootResponses",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "TEXT", nullable: false),
                    ResponseKey = table.Column<string>(type: "TEXT", nullable: false),
                    CapturedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    Present = table.Column<bool>(type: "INTEGER", nullable: false),
                    Payload = table.Column<byte[]>(type: "BLOB", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationRootResponses", x => x.Reference);
                    table.CheckConstraint("CK_FoundationRootResponses_Payload", "octet_length(\"Payload\") <= 16728064 AND (\"Present\" OR \"Payload\" IS NULL)");
                    table.CheckConstraint("CK_FoundationRootResponses_ResponseKey", "length(\"ResponseKey\") = 64");
                    table.ForeignKey(
                        name: "FK_FoundationRootResponses_FoundationRootBirths_Reference",
                        column: x => x.Reference,
                        principalTable: "FoundationRootBirths",
                        principalColumn: "Reference");
                });

            migrationBuilder.CreateTable(
                name: "FoundationScheduleLineage",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "TEXT", nullable: false),
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    RootReference = table.Column<string>(type: "TEXT", nullable: false),
                    Retired = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationScheduleLineage", x => x.Reference);
                    table.ForeignKey(
                        name: "FK_FoundationScheduleLineage_FoundationRootBirths_Reference",
                        column: x => x.Reference,
                        principalTable: "FoundationRootBirths",
                        principalColumn: "Reference");
                    table.ForeignKey(
                        name: "FK_FoundationScheduleLineage_FoundationRootBirths_RootReference",
                        column: x => x.RootReference,
                        principalTable: "FoundationRootBirths",
                        principalColumn: "Reference");
                });

            migrationBuilder.CreateTable(
                name: "FoundationScheduleRoots",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    Definition = table.Column<string>(type: "TEXT", nullable: false),
                    Reference = table.Column<string>(type: "TEXT", nullable: false),
                    ActorType = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationScheduleRoots", x => new { x.Tenant, x.Key });
                    table.UniqueConstraint("AK_FoundationScheduleRoots_Reference", x => x.Reference);
                    table.ForeignKey(
                        name: "FK_FoundationScheduleRoots_FoundationRootBirths_Reference",
                        column: x => x.Reference,
                        principalTable: "FoundationRootBirths",
                        principalColumn: "Reference");
                });

            migrationBuilder.CreateTable(
                name: "Instances",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", nullable: false),
                    Partition = table.Column<int>(type: "INTEGER", nullable: false),
                    Model = table.Column<string>(type: "TEXT", nullable: false),
                    Definition = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    State = table.Column<string>(type: "TEXT", nullable: false),
                    Jobs = table.Column<string>(type: "TEXT", nullable: true),
                    NextJobGeneration = table.Column<long>(type: "INTEGER", nullable: true),
                    CustomHandles = table.Column<string>(type: "TEXT", nullable: true),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    Parent = table.Column<string>(type: "TEXT", nullable: true),
                    Fault = table.Column<string>(type: "TEXT", nullable: true),
                    History = table.Column<int>(type: "INTEGER", nullable: false),
                    Suspended = table.Column<bool>(type: "INTEGER", nullable: false),
                    Children = table.Column<string>(type: "TEXT", nullable: true),
                    StateVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    Retired = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    FoundationReference = table.Column<string>(type: "TEXT", nullable: true),
                    FoundationTenant = table.Column<string>(type: "TEXT", nullable: true),
                    FoundationHeader = table.Column<string>(type: "TEXT", nullable: true),
                    FoundationWriteRevision = table.Column<long>(type: "INTEGER", nullable: true),
                    FoundationTerminalRevision = table.Column<long>(type: "INTEGER", nullable: true),
                    FoundationTerminalAt = table.Column<long>(type: "INTEGER", nullable: true),
                    FoundationStateWire = table.Column<byte[]>(type: "BLOB", nullable: true),
                    FoundationParkAt = table.Column<long>(type: "INTEGER", nullable: true),
                    FoundationParkRevision = table.Column<long>(type: "INTEGER", nullable: true),
                    FoundationParkGeneration = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 0L),
                    FoundationParkJobResult = table.Column<string>(type: "TEXT", nullable: true),
                    FoundationParkLiveJob = table.Column<string>(type: "TEXT", nullable: true),
                    FoundationParkClearing = table.Column<string>(type: "TEXT", nullable: true),
                    FoundationParkClearingKind = table.Column<string>(type: "TEXT", nullable: true),
                    FoundationParkCleared = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Instances", x => x.Id);
                    table.CheckConstraint("CK_Instances_ParkClearing", "(\"FoundationParkClearing\" IS NULL) = (\"FoundationParkCleared\" IS NULL) AND (\"FoundationParkClearing\" IS NULL) = (\"FoundationParkClearingKind\" IS NULL) AND (\"FoundationParkClearing\" IS NULL OR \"Status\" = 2 AND \"FoundationParkAt\" IS NOT NULL AND \"FoundationParkCleared\" > 0 AND \"FoundationParkClearingKind\" IN ('kernel.terminate', 'kernel.delete'))");
                    table.CheckConstraint("CK_Instances_ParkGeneration", "\"FoundationParkGeneration\" >= 0");
                    table.CheckConstraint("CK_Instances_ParkRevision", "\"FoundationParkRevision\" > 0");
                    table.ForeignKey(
                        name: "FK_Instances_FoundationRootBirths_FoundationReference",
                        column: x => x.FoundationReference,
                        principalTable: "FoundationRootBirths",
                        principalColumn: "Reference");
                });

            migrationBuilder.CreateTable(
                name: "FoundationAssignmentPayloadReads",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", nullable: false),
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    Reference = table.Column<string>(type: "TEXT", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    Ordinal = table.Column<int>(type: "INTEGER", nullable: false),
                    ReadAt = table.Column<long>(type: "INTEGER", nullable: false),
                    Subject = table.Column<string>(type: "TEXT", nullable: false),
                    Correlation = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationAssignmentPayloadReads", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FoundationAssignmentPayloadReads_FoundationAssignmentOccurrences_Tenant_Reference_Revision_Ordinal",
                        columns: x => new { x.Tenant, x.Reference, x.Revision, x.Ordinal },
                        principalTable: "FoundationAssignmentOccurrences",
                        principalColumns: new[] { "Tenant", "Reference", "Revision", "Ordinal" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FoundationAssignmentPayloads",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    Reference = table.Column<string>(type: "TEXT", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    Ordinal = table.Column<int>(type: "INTEGER", nullable: false),
                    ExpiresAt = table.Column<long>(type: "INTEGER", nullable: false),
                    Payload = table.Column<byte[]>(type: "BLOB", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationAssignmentPayloads", x => new { x.Tenant, x.Reference, x.Revision, x.Ordinal });
                    table.ForeignKey(
                        name: "FK_FoundationAssignmentPayloads_FoundationAssignmentOccurrences_Tenant_Reference_Revision_Ordinal",
                        columns: x => new { x.Tenant, x.Reference, x.Revision, x.Ordinal },
                        principalTable: "FoundationAssignmentOccurrences",
                        principalColumns: new[] { "Tenant", "Reference", "Revision", "Ordinal" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FoundationJournalPlaybackScopes",
                columns: table => new
                {
                    Partition = table.Column<int>(type: "INTEGER", nullable: false),
                    Actor = table.Column<string>(type: "TEXT", nullable: false),
                    Scope = table.Column<string>(type: "TEXT", nullable: false),
                    Activity = table.Column<string>(type: "TEXT", nullable: false),
                    Ordinal = table.Column<long>(type: "INTEGER", nullable: false),
                    Sequence = table.Column<long>(type: "INTEGER", nullable: false),
                    Known = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationJournalPlaybackScopes", x => new { x.Partition, x.Actor, x.Scope, x.Activity });
                    table.CheckConstraint("CK_FoundationJournalPlaybackScopes_Known", "\"Known\" = 1 OR (\"Known\" = 0 AND \"Scope\" = \"Activity\")");
                    table.CheckConstraint("CK_FoundationJournalPlaybackScopes_Ordinal", "\"Ordinal\" >= 0");
                    table.CheckConstraint("CK_FoundationJournalPlaybackScopes_Sequence", "\"Sequence\" > 0");
                    table.ForeignKey(
                        name: "FK_FoundationJournalPlaybackScopes_FoundationJournalPlayback_Partition_Actor_Activity",
                        columns: x => new { x.Partition, x.Actor, x.Activity },
                        principalTable: "FoundationJournalPlayback",
                        principalColumns: new[] { "Partition", "Actor", "Activity" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FoundationKeyReceipts",
                columns: table => new
                {
                    Actor = table.Column<string>(type: "TEXT", nullable: false),
                    Operation = table.Column<string>(type: "TEXT", nullable: false),
                    Fingerprint = table.Column<string>(type: "TEXT", nullable: false),
                    Generation = table.Column<long>(type: "INTEGER", nullable: false),
                    Reference = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationKeyReceipts", x => new { x.Actor, x.Operation });
                    table.CheckConstraint("CK_FoundationKeyReceipts_Generation", "\"Generation\" > 0");
                    table.ForeignKey(
                        name: "FK_FoundationKeyReceipts_FoundationKeyBindings_Actor",
                        column: x => x.Actor,
                        principalTable: "FoundationKeyBindings",
                        principalColumn: "Actor");
                    table.ForeignKey(
                        name: "FK_FoundationKeyReceipts_FoundationRootBirths_Reference",
                        column: x => x.Reference,
                        principalTable: "FoundationRootBirths",
                        principalColumn: "Reference");
                });

            migrationBuilder.CreateTable(
                name: "FoundationScheduleControls",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "TEXT", nullable: false),
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    Definition = table.Column<string>(type: "TEXT", nullable: false),
                    ActorType = table.Column<string>(type: "TEXT", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    Fingerprint = table.Column<string>(type: "TEXT", nullable: false),
                    Reference = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FoundationScheduleControls", x => new { x.Tenant, x.Key });
                    table.ForeignKey(
                        name: "FK_FoundationScheduleControls_FoundationScheduleRoots_Reference",
                        column: x => x.Reference,
                        principalTable: "FoundationScheduleRoots",
                        principalColumn: "Reference");
                });

            migrationBuilder.InsertData(
                table: "FoundationScheduleOwnerMode",
                columns: new[] { "Singleton", "ScheduleActor", "WorkerTenant" },
                values: new object[] { 1, null, null });

            migrationBuilder.InsertData(
                table: "KernelStoreVersions",
                columns: new[] { "Id", "JournalCodec", "MessageProtocol", "StoreSchema" },
                values: new object[] { 1, 1, 160, 3 });

            migrationBuilder.CreateIndex(
                name: "IX___ElsaDatabaseIdentity_ElsaActorFoundation_SchemaVersion",
                table: "__ElsaDatabaseIdentity_ElsaActorFoundation",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX___ElsaSchemaFinalization_ElsaActorFoundation_SchemaVersion",
                table: "__ElsaSchemaFinalization_ElsaActorFoundation",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_Events_KeepUntil",
                table: "Events",
                column: "KeepUntil");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationActorList_Correlation",
                table: "FoundationActorList",
                columns: new[] { "Tenant", "CorrelationKey", "SortAt", "Reference" },
                filter: "\"CorrelationKey\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationActorList_Definition",
                table: "FoundationActorList",
                columns: new[] { "Tenant", "DefinitionKey", "SortAt", "Reference" });

            migrationBuilder.CreateIndex(
                name: "IX_FoundationActorList_Parked",
                table: "FoundationActorList",
                columns: new[] { "Tenant", "Reference" },
                filter: "\"ParkAt\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationActorList_Status",
                table: "FoundationActorList",
                columns: new[] { "Tenant", "Status", "SortAt", "Reference" });

            migrationBuilder.CreateIndex(
                name: "IX_FoundationActorList_Time",
                table: "FoundationActorList",
                columns: new[] { "Tenant", "SortAt", "Reference" });

            migrationBuilder.CreateIndex(
                name: "IX_FoundationAssignmentPayloadReads_Occurrence",
                table: "FoundationAssignmentPayloadReads",
                columns: new[] { "Tenant", "Reference", "Revision", "Ordinal" });

            migrationBuilder.CreateIndex(
                name: "IX_FoundationAssignmentPayloads_Expiry",
                table: "FoundationAssignmentPayloads",
                columns: new[] { "Tenant", "ExpiresAt", "Reference", "Revision", "Ordinal" });

            migrationBuilder.CreateIndex(
                name: "IX_FoundationAuthoredStandaloneEventTransfers_Page",
                table: "FoundationAuthoredStandaloneEventTransfers",
                columns: new[] { "CommittedAt", "Occurrence" });

            migrationBuilder.CreateIndex(
                name: "IX_FoundationDirectReceipts_Until",
                table: "FoundationDirectReceipts",
                column: "Until");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationEventStartRegistrations_Match",
                table: "FoundationEventStartRegistrations",
                columns: new[] { "Tenant", "Key", "Slot", "Node" });

            migrationBuilder.CreateIndex(
                name: "IX_FoundationEventStartTargets_Pending",
                table: "FoundationEventStartTargets",
                columns: new[] { "Tenant", "Id" },
                filter: "\"Reference\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationEventStartTargets_Receipt",
                table: "FoundationEventStartTargets",
                columns: new[] { "Tenant", "ReceiptUntil", "Id" },
                filter: "\"Reference\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationEventStartTargets_Reference",
                table: "FoundationEventStartTargets",
                column: "Reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FoundationEventStartTargets_Scan",
                table: "FoundationEventStartTargets",
                columns: new[] { "Tenant", "Ordinal" },
                filter: "\"Reference\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationEventStartTargets_SlotPending",
                table: "FoundationEventStartTargets",
                columns: new[] { "Tenant", "Slot", "Revision" },
                filter: "\"Reference\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationEventStartTargets_Tenant_Id",
                table: "FoundationEventStartTargets",
                columns: new[] { "Tenant", "Id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FoundationJournalPlayback_Partition_Actor_Ordinal",
                table: "FoundationJournalPlayback",
                columns: new[] { "Partition", "Actor", "Ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FoundationJournalPlayback_Partition_Actor_Sequence",
                table: "FoundationJournalPlayback",
                columns: new[] { "Partition", "Actor", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "kernel_playback_commit",
                table: "FoundationJournalPlayback",
                columns: new[] { "Partition", "Position" });

            migrationBuilder.CreateIndex(
                name: "IX_FoundationJournalPlaybackInvalid_Partition_Position",
                table: "FoundationJournalPlaybackInvalid",
                columns: new[] { "Partition", "Position" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "kernel_playback_scope_member",
                table: "FoundationJournalPlaybackScopes",
                columns: new[] { "Partition", "Actor", "Activity" });

            migrationBuilder.CreateIndex(
                name: "kernel_playback_scope_rank",
                table: "FoundationJournalPlaybackScopes",
                columns: new[] { "Partition", "Actor", "Scope", "Ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "kernel_playback_scope_sequence",
                table: "FoundationJournalPlaybackScopes",
                columns: new[] { "Partition", "Actor", "Scope", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "kernel_playback_scope_unknown",
                table: "FoundationJournalPlaybackScopes",
                columns: new[] { "Partition", "Actor", "Sequence" },
                filter: "\"Known\" = 0");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationKeyBindings_Reference",
                table: "FoundationKeyBindings",
                column: "Reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FoundationOperatorReceipts_Until",
                table: "FoundationOperatorReceipts",
                column: "Until");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationPagedEventStarts_Slot",
                table: "FoundationPagedEventStarts",
                columns: new[] { "Tenant", "Slot", "Revision" });

            migrationBuilder.CreateIndex(
                name: "IX_FoundationPreparedRootStarts_Deadline",
                table: "FoundationPreparedRootStarts",
                columns: new[] { "Tenant", "Deadline", "Reference" });

            migrationBuilder.CreateIndex(
                name: "IX_FoundationProtectedTimedJobs_Actor",
                table: "FoundationProtectedTimedJobs",
                column: "Actor");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationPublicEventDispatch_Ticket",
                table: "FoundationPublicEventDispatch",
                column: "Ticket",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FoundationPublicEventLiveWaits_CatchUp",
                table: "FoundationPublicEventLiveWaits",
                columns: new[] { "Tenant", "Key", "Instance", "Wait" },
                filter: "\"CatchAfter\" < \"CatchThrough\"");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationPublicEventPublications_Cleanup",
                table: "FoundationPublicEventPublications",
                columns: new[] { "CleanupAt", "Ordinal" });

            migrationBuilder.CreateIndex(
                name: "IX_FoundationPublicEventPublications_Operation",
                table: "FoundationPublicEventPublications",
                columns: new[] { "Tenant", "Key", "Operation", "Incarnation" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FoundationPublicEventPublications_Replay",
                table: "FoundationPublicEventPublications",
                columns: new[] { "Tenant", "Key", "Operation" },
                unique: true,
                filter: "\"ReceiptUntil\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationPublicEventPublications_Retained",
                table: "FoundationPublicEventPublications",
                columns: new[] { "Tenant", "Key", "Ordinal" });

            migrationBuilder.CreateIndex(
                name: "IX_FoundationPublicEventStarts_CatchUp",
                table: "FoundationPublicEventStarts",
                columns: new[] { "Tenant", "Key", "Wait" },
                filter: "\"CatchAfter\" < \"CatchThrough\"");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationPublicEventTargets_Pending",
                table: "FoundationPublicEventTargets",
                columns: new[] { "Tenant", "Publication", "Wait" },
                filter: "\"Reference\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationPublicEventTargets_Reference",
                table: "FoundationPublicEventTargets",
                column: "Reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FoundationRootBirths_Actor_Creation",
                table: "FoundationRootBirths",
                columns: new[] { "Actor", "Creation" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FoundationRootBirths_Executable",
                table: "FoundationRootBirths",
                columns: new[] { "Tenant", "Executable" },
                filter: "\"Executable\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationRootReceipts_Until",
                table: "FoundationRootReceipts",
                column: "Until");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationScheduleLineage_Cohort",
                table: "FoundationScheduleLineage",
                columns: new[] { "Tenant", "RootReference", "Retired" });

            migrationBuilder.CreateIndex(
                name: "IX_FoundationScheduleRoots_Definition",
                table: "FoundationScheduleRoots",
                columns: new[] { "Tenant", "Definition", "Key" });

            migrationBuilder.CreateIndex(
                name: "IX_FoundationSequencedJournal_Partition_Actor_Revision",
                table: "FoundationSequencedJournal",
                columns: new[] { "Partition", "Actor", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FoundationWorkerAssignments_OriginSlot",
                table: "FoundationWorkerAssignments",
                columns: new[] { "Tenant", "OriginPartition", "OriginActor", "OriginCreation", "Slot" },
                unique: true,
                filter: "\"Slot\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationWorkerAssignments_PendingResult",
                table: "FoundationWorkerAssignments",
                columns: new[] { "Partition", "Tenant", "Actor", "Creation", "Generation" },
                filter: "\"PendingResult\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationWorkerAssignments_Queued",
                table: "FoundationWorkerAssignments",
                columns: new[] { "Tenant", "Partition", "Actor", "Creation", "Generation" },
                filter: "\"Slot\" IS NULL AND \"ReceiptUntil\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationWorkerAssignments_ReceiptDue",
                table: "FoundationWorkerAssignments",
                columns: new[] { "Tenant", "ReceiptUntil" },
                filter: "\"ReceiptUntil\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationWorkflowHistory_Chronology",
                table: "FoundationWorkflowHistory",
                columns: new[] { "Tenant", "UpdatedAt", "Reference" },
                descending: new[] { false, true, false });

            migrationBuilder.CreateIndex(
                name: "IX_FoundationRootJournal_Outcome",
                table: "Journal",
                columns: new[] { "Instance", "Partition", "Revision" },
                filter: "\"Entries\" GLOB '{\"Outcome\":*'");

            migrationBuilder.CreateIndex(
                name: "IX_Journal_Partition_Instance_Position",
                table: "Journal",
                columns: new[] { "Partition", "Instance", "Position" });

            migrationBuilder.CreateIndex(
                name: "IX_FoundationRootInbox_CohortGroups",
                table: "Messages",
                columns: new[] { "Partition", "Seen", "Due", "Seq", "Target" },
                filter: "\"EventMatch\" IS NULL AND NOT \"Done\" AND \"InboxScope\" = -4 AND \"Id\" GLOB 'operator/*'");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationRootInbox_CohortSequence",
                table: "Messages",
                columns: new[] { "Partition", "Seq", "Target", "Due", "Seen" },
                filter: "\"EventMatch\" IS NULL AND NOT \"Done\" AND \"InboxScope\" = -4 AND \"Id\" GLOB 'operator/*'");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationRootInbox_Inspectable",
                table: "Messages",
                columns: new[] { "Partition", "Target", "Seq", "Id" },
                filter: "\"InboxScope\" = -4 AND \"EventMatch\" IS NULL AND (NOT \"Done\" OR \"FoundationKeptBy\" IN (0, 1))");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationRootInbox_Kept",
                table: "Messages",
                columns: new[] { "Partition", "Target", "Seq", "Id", "InboxScope" },
                filter: "\"FoundationKeptBy\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationRootInbox_LiveJob",
                table: "Messages",
                columns: new[] { "Partition", "Target", "JobGeneration", "Seq", "Id" },
                filter: "\"InboxScope\" = -7 AND NOT \"Done\" AND \"FoundationKeptBy\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationRootInbox_ParkTimers",
                table: "Messages",
                columns: new[] { "Partition", "Target", "Id" },
                filter: "\"InboxScope\" = -5 AND \"EventMatch\" IS NULL AND \"Kind\" = '!foundation-self-timer/1' AND (NOT \"Done\" OR \"FoundationKeptBy\" IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationRootInbox_Pending",
                table: "Messages",
                columns: new[] { "Partition", "Target", "Seq", "Id" },
                filter: "\"InboxScope\" = -4 AND \"EventMatch\" IS NULL AND NOT \"Done\"");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationRootInbox_RecordedJobResult",
                table: "Messages",
                columns: new[] { "Partition", "Target", "JobGeneration" },
                filter: "\"InboxScope\" = -7 AND \"Kind\" = 'job-finished'");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationRootInbox_Released",
                table: "Messages",
                columns: new[] { "Partition", "Target", "FoundationReleasedBy", "Seq" },
                filter: "\"InboxScope\" IN (-4, -5) AND \"EventMatch\" IS NULL AND NOT \"Done\" AND \"FoundationReleasedBy\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationRootInbox_TerminalSelf",
                table: "Messages",
                columns: new[] { "Partition", "Target", "Id" },
                filter: "\"InboxScope\" = -5 AND \"EventMatch\" IS NULL AND \"FoundationKeptBy\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FoundationRootOperators_Pending",
                table: "Messages",
                columns: new[] { "Partition", "Target", "Seq", "Due" },
                filter: "\"InboxScope\" = -4 AND \"Id\" GLOB 'operator/*' AND NOT \"Done\"");

            migrationBuilder.CreateIndex(
                name: "IX_Messages_Partition_Due",
                table: "Messages",
                columns: new[] { "Partition", "Due" },
                filter: "NOT \"Done\"");

            migrationBuilder.CreateIndex(
                name: "IX_Messages_Partition_Seq",
                table: "Messages",
                columns: new[] { "Partition", "Seq" });

            migrationBuilder.CreateIndex(
                name: "IX_Subscriptions_Instance",
                table: "Subscriptions",
                column: "Instance");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "__ElsaDatabaseIdentity_ElsaActorFoundation");

            migrationBuilder.DropTable(
                name: "__ElsaSchemaFinalization_ElsaActorFoundation");

            migrationBuilder.DropTable(
                name: "Events");

            migrationBuilder.DropTable(
                name: "FoundationAssignmentPayloadReads");

            migrationBuilder.DropTable(
                name: "FoundationAssignmentPayloads");

            migrationBuilder.DropTable(
                name: "FoundationAuthoredStandaloneEventHost");

            migrationBuilder.DropTable(
                name: "FoundationAuthoredStandaloneEventTransfers");

            migrationBuilder.DropTable(
                name: "FoundationDirectReceipts");

            migrationBuilder.DropTable(
                name: "FoundationEventStartRegistrations");

            migrationBuilder.DropTable(
                name: "FoundationEventStartTargets");

            migrationBuilder.DropTable(
                name: "FoundationJournalPlaybackInvalid");

            migrationBuilder.DropTable(
                name: "FoundationJournalPlaybackScopes");

            migrationBuilder.DropTable(
                name: "FoundationKeyReceipts");

            migrationBuilder.DropTable(
                name: "FoundationOperatorReceipts");

            migrationBuilder.DropTable(
                name: "FoundationPagedEventStarts");

            migrationBuilder.DropTable(
                name: "FoundationParkSkippedEvents");

            migrationBuilder.DropTable(
                name: "FoundationPreparedRootStarts");

            migrationBuilder.DropTable(
                name: "FoundationPreparedWaitReceipts");

            migrationBuilder.DropTable(
                name: "FoundationProtectedTimedJobs");

            migrationBuilder.DropTable(
                name: "FoundationPublicEventDispatch");

            migrationBuilder.DropTable(
                name: "FoundationPublicEventHorizons");

            migrationBuilder.DropTable(
                name: "FoundationPublicEventHost");

            migrationBuilder.DropTable(
                name: "FoundationPublicEventLiveReceipts");

            migrationBuilder.DropTable(
                name: "FoundationPublicEventLiveWaits");

            migrationBuilder.DropTable(
                name: "FoundationPublicEventStarts");

            migrationBuilder.DropTable(
                name: "FoundationPublicEventTargets");

            migrationBuilder.DropTable(
                name: "FoundationRetentionPolicies");

            migrationBuilder.DropTable(
                name: "FoundationRootChildCascades");

            migrationBuilder.DropTable(
                name: "FoundationRootReceipts");

            migrationBuilder.DropTable(
                name: "FoundationRootResponses");

            migrationBuilder.DropTable(
                name: "FoundationScheduleControls");

            migrationBuilder.DropTable(
                name: "FoundationScheduleLineage");

            migrationBuilder.DropTable(
                name: "FoundationScheduleOwnerMode");

            migrationBuilder.DropTable(
                name: "FoundationWorkerAssignments");

            migrationBuilder.DropTable(
                name: "FoundationWorkflowTerminalOutputs");

            migrationBuilder.DropTable(
                name: "Instances");

            migrationBuilder.DropTable(
                name: "KernelStoreVersions");

            migrationBuilder.DropTable(
                name: "Nodes");

            migrationBuilder.DropTable(
                name: "Projections");

            migrationBuilder.DropTable(
                name: "Views");

            migrationBuilder.DropTable(
                name: "FoundationAssignmentOccurrences");

            migrationBuilder.DropTable(
                name: "FoundationEventStartSlots");

            migrationBuilder.DropTable(
                name: "FoundationJournalPlayback");

            migrationBuilder.DropTable(
                name: "FoundationKeyBindings");

            migrationBuilder.DropTable(
                name: "Messages");

            migrationBuilder.DropTable(
                name: "FoundationRootIssuer");

            migrationBuilder.DropTable(
                name: "FoundationPublicEventPublications");

            migrationBuilder.DropTable(
                name: "Subscriptions");

            migrationBuilder.DropTable(
                name: "FoundationScheduleRoots");

            migrationBuilder.DropTable(
                name: "FoundationWorkflowHistory");

            migrationBuilder.DropTable(
                name: "FoundationSequencedJournal");

            migrationBuilder.DropTable(
                name: "FoundationRootBirths");

            migrationBuilder.DropTable(
                name: "FoundationActorList");

            migrationBuilder.DropTable(
                name: "Journal");

            migrationBuilder.DropTable(
                name: "Partitions");
        }
    }
}
