using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Migrations.ActorFoundation.MySql
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "__ElsaDatabaseIdentity_ElsaActorFoundation",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    DatabaseIdentity = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    SchemaVersion = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "utf8mb4_0900_bin")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK___ElsaDatabaseIdentity_ElsaActorFoundation", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "__ElsaSchemaFinalization_ElsaActorFoundation",
                columns: table => new
                {
                    Family = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_0900_bin"),
                    SchemaVersion = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "utf8mb4_0900_bin"),
                    DatabaseIdentity = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    FinalizedVersion = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "utf8mb4_0900_bin"),
                    IntentJson = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    HoldsJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    HistoryJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    FinishJson = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    FinishHistoryJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK___ElsaSchemaFinalization_ElsaActorFoundation", x => x.Family);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_actor",
                columns: table => new
                {
                    Id = table.Column<string>(type: "varchar(191)", maxLength: 191, nullable: false, collation: "utf8mb4_0900_bin"),
                    Partition = table.Column<int>(type: "int", nullable: false),
                    Model = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Definition = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Status = table.Column<int>(type: "int", nullable: false),
                    State = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Jobs = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    NextJobGeneration = table.Column<long>(type: "bigint", nullable: true),
                    CustomHandles = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Parent = table.Column<string>(type: "varchar(191)", maxLength: 191, nullable: true, collation: "utf8mb4_0900_bin"),
                    Fault = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    History = table.Column<int>(type: "int", nullable: false),
                    Suspended = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Children = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    StateVersion = table.Column<int>(type: "int", nullable: false),
                    Retired = table.Column<bool>(type: "tinyint(1)", nullable: false, defaultValue: false),
                    KeepUntil = table.Column<long>(type: "bigint", nullable: true),
                    Reference = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    Tenant = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    Header = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    WriteRevision = table.Column<long>(type: "bigint", nullable: true),
                    TerminalRevision = table.Column<long>(type: "bigint", nullable: true),
                    TerminalAt = table.Column<long>(type: "bigint", nullable: true),
                    StateWire = table.Column<byte[]>(type: "longblob", nullable: true),
                    ParkAt = table.Column<long>(type: "bigint", nullable: true),
                    ParkRevision = table.Column<long>(type: "bigint", nullable: true),
                    ParkGeneration = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                    ParkJobResult = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    ParkLiveJob = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    ParkClearing = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    ParkClearingKind = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    ParkCleared = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_actor", x => x.Id);
                    table.CheckConstraint("CK_elsa_engine_actor_ParkClearing", "(`ParkClearing` IS NULL) = (`ParkCleared` IS NULL) AND (`ParkClearing` IS NULL) = (`ParkClearingKind` IS NULL) AND (`ParkClearing` IS NULL OR `Status` = 2 AND `ParkAt` IS NOT NULL AND `ParkCleared` > 0 AND `ParkClearingKind` IN ('kernel.terminate', 'kernel.delete'))");
                    table.CheckConstraint("CK_elsa_engine_actor_ParkGeneration", "`ParkGeneration` >= 0");
                    table.CheckConstraint("CK_elsa_engine_actor_ParkRevision", "`ParkRevision` > 0");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_actor_list",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Reference = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Status = table.Column<int>(type: "int", nullable: false),
                    EndedAt = table.Column<long>(type: "bigint", nullable: true),
                    Type = table.Column<string>(type: "json", nullable: false),
                    Labels = table.Column<string>(type: "json", nullable: false),
                    TerminalRevision = table.Column<long>(type: "bigint", nullable: true),
                    ParkAt = table.Column<long>(type: "bigint", nullable: true),
                    ParkFault = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    ParkRevision = table.Column<long>(type: "bigint", nullable: true),
                    ParkResolution = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    SortAt = table.Column<long>(type: "bigint", nullable: false),
                    DefinitionKey = table.Column<byte[]>(type: "varbinary(32)", maxLength: 32, nullable: true),
                    CorrelationKey = table.Column<byte[]>(type: "varbinary(32)", maxLength: 32, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_actor_list", x => new { x.Tenant, x.Reference });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_authored_event_host",
                columns: table => new
                {
                    Singleton = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Tenant = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_authored_event_host", x => x.Singleton);
                    table.CheckConstraint("CK_elsa_engine_authored_event_host_Singleton", "`Singleton` = true");
                    table.CheckConstraint("CK_elsa_engine_authored_event_host_Tenant", "char_length(`Tenant`) BETWEEN 1 AND 64");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_authored_event_transfer",
                columns: table => new
                {
                    Occurrence = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Publisher = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Partition = table.Column<int>(type: "int", nullable: false),
                    EventName = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Payload = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    PayloadEscaped = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    CommittedAt = table.Column<long>(type: "bigint", nullable: false),
                    Fingerprint = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_authored_event_transfer", x => x.Occurrence);
                    table.CheckConstraint("CK_elsa_engine_authored_event_transfer_CommittedAt", "`CommittedAt` > 0");
                    table.CheckConstraint("CK_elsa_engine_authored_event_transfer_EventName", "octet_length(`EventName`) BETWEEN 1 AND 256");
                    table.CheckConstraint("CK_elsa_engine_authored_event_transfer_Fingerprint", "char_length(`Fingerprint`) = 64");
                    table.CheckConstraint("CK_elsa_engine_authored_event_transfer_Occurrence", "char_length(`Occurrence`) = 64");
                    table.CheckConstraint("CK_elsa_engine_authored_event_transfer_Partition", "`Partition` >= 0");
                    table.CheckConstraint("CK_elsa_engine_authored_event_transfer_Payload", "octet_length(`Payload`) <= 16621568");
                    table.CheckConstraint("CK_elsa_engine_authored_event_transfer_PayloadEscaped", "`PayloadEscaped` IN (false, true) AND (NOT `PayloadEscaped` OR `Payload` IS NOT NULL)");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_child_cascade",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Jobs = table.Column<string>(type: "json", nullable: true),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Cursor = table.Column<int>(type: "int", nullable: false),
                    Children = table.Column<string>(type: "json", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_child_cascade", x => x.Reference);
                    table.CheckConstraint("CK_elsa_engine_child_cascade_Children", "json_type(`Children`) = 'ARRAY' AND `Cursor` < json_length(`Children`) + coalesce(json_length(`Jobs`, '$.Entries'), 0)");
                    table.CheckConstraint("CK_elsa_engine_child_cascade_Cursor", "`Cursor` > 0");
                    table.CheckConstraint("CK_elsa_engine_child_cascade_Jobs", "`Jobs` IS NULL OR coalesce(json_type(json_extract(`Jobs`, '$.Entries')) = 'ARRAY' AND json_length(`Jobs`, '$.Entries') > 0, false)");
                    table.CheckConstraint("CK_elsa_engine_child_cascade_Revision", "`Revision` > 0");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_direct_receipt",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Operation = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Until = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_direct_receipt", x => new { x.Reference, x.Operation });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_event_dispatch",
                columns: table => new
                {
                    Occurrence = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Ticket = table.Column<string>(type: "varchar(512)", maxLength: 512, nullable: false, collation: "utf8mb4_0900_bin"),
                    Target = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Partition = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    LiveThroughActor = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    LiveThroughWait = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    LiveComplete = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    StartThrough = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    StartsComplete = table.Column<bool>(type: "tinyint(1)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_event_dispatch", x => x.Occurrence);
                    table.CheckConstraint("CK_elsa_engine_event_dispatch_LiveThrough", "(`LiveThroughActor` IS NULL) = (`LiveThroughWait` IS NULL)");
                    table.CheckConstraint("CK_elsa_engine_event_dispatch_Order", "`LiveComplete` OR (`StartThrough` IS NULL AND NOT `StartsComplete`)");
                    table.CheckConstraint("CK_elsa_engine_event_dispatch_Partition", "`Partition` >= 0");
                    table.CheckConstraint("CK_elsa_engine_event_dispatch_Status", "`Status` IN (0, 1, 2)");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_event_horizon",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Through = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_event_horizon", x => x.Tenant);
                    table.CheckConstraint("CK_elsa_engine_event_horizon_Through", "`Through` >= 0");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_event_live_receipt",
                columns: table => new
                {
                    Occurrence = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Delivery = table.Column<string>(type: "varchar(512)", maxLength: 512, nullable: false, collation: "utf8mb4_0900_bin")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_event_live_receipt", x => new { x.Occurrence, x.Delivery });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_event_publication",
                columns: table => new
                {
                    Ordinal = table.Column<long>(type: "bigint AUTO_INCREMENT", nullable: false),
                    Tenant = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Key = table.Column<string>(type: "varchar(321)", maxLength: 321, nullable: false, collation: "utf8mb4_0900_bin"),
                    Operation = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Incarnation = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false, collation: "utf8mb4_0900_bin"),
                    Occurrence = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    EventId = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Payload = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    PayloadEscaped = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    ReceiptUntil = table.Column<long>(type: "bigint", nullable: true),
                    KeepUntil = table.Column<long>(type: "bigint", nullable: true),
                    CleanupAt = table.Column<long>(type: "bigint", nullable: false),
                    HasReceipt = table.Column<bool>(type: "tinyint(1)", nullable: true, computedColumnSql: "CASE WHEN `ReceiptUntil` IS NOT NULL THEN 1 END")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_event_publication", x => x.Ordinal);
                    table.UniqueConstraint("AK_elsa_engine_event_publication_Occurrence", x => x.Occurrence);
                    table.CheckConstraint("CK_elsa_engine_event_publication_Payload", "NOT `PayloadEscaped` OR `Payload` IS NOT NULL");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_event_start_page",
                columns: table => new
                {
                    Occurrence = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Slot = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_0900_bin"),
                    Node = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_0900_bin"),
                    Tenant = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Key = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Authority = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_event_start_page", x => new { x.Occurrence, x.Slot, x.Node });
                    table.CheckConstraint("CK_elsa_engine_event_start_page_Revision", "`Revision` > 0");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_event_start_registration",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Slot = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_0900_bin"),
                    Ordinal = table.Column<int>(type: "int", nullable: false),
                    Node = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_0900_bin"),
                    Key = table.Column<string>(type: "varchar(321)", maxLength: 321, nullable: false, collation: "utf8mb4_0900_bin"),
                    Authority = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_event_start_registration", x => new { x.Tenant, x.Slot, x.Ordinal });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_event_start_slot",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Slot = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_0900_bin"),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Fingerprint = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_event_start_slot", x => new { x.Tenant, x.Slot });
                    table.CheckConstraint("CK_elsa_engine_event_start_slot_Revision", "`Revision` > 0");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_event_start_target",
                columns: table => new
                {
                    Ordinal = table.Column<long>(type: "bigint AUTO_INCREMENT", nullable: false),
                    Tenant = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Id = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Slot = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_0900_bin"),
                    Node = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Key = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    EventId = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Authority = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    Payload = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    Reference = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true, collation: "utf8mb4_0900_bin"),
                    Intent = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    BirthFingerprint = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    ReceiptUntil = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_event_start_target", x => x.Ordinal);
                    table.CheckConstraint("CK_elsa_engine_event_start_target_ReceiptUntil", "`ReceiptUntil` >= 0");
                    table.CheckConstraint("CK_elsa_engine_event_start_target_Revision", "`Revision` > 0");
                    table.CheckConstraint("CK_elsa_engine_event_start_target_State", "(`Reference` IS NULL AND `Authority` IS NOT NULL AND `Intent` IS NULL AND `BirthFingerprint` IS NULL) OR (`Reference` IS NOT NULL AND `Authority` IS NULL AND `Payload` IS NULL AND `Intent` IS NOT NULL AND `BirthFingerprint` IS NOT NULL)");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_event_start_wait",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Key = table.Column<string>(type: "varchar(321)", maxLength: 321, nullable: false, collation: "utf8mb4_0900_bin"),
                    Wait = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_0900_bin"),
                    Incarnation = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Start = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    RetainFrom = table.Column<long>(type: "bigint", nullable: false),
                    CatchAfter = table.Column<long>(type: "bigint", nullable: false),
                    CatchThrough = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_event_start_wait", x => new { x.Tenant, x.Key, x.Wait });
                    table.CheckConstraint("CK_elsa_engine_event_start_wait_CatchUp", "`CatchAfter` <= `CatchThrough`");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_event_target",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Publication = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Registration = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false, collation: "utf8mb4_0900_bin"),
                    Key = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Wait = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_0900_bin"),
                    EventId = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Start = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Payload = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    PayloadEscaped = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Reference = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true, collation: "utf8mb4_0900_bin")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_event_target", x => new { x.Tenant, x.Publication, x.Registration });
                    table.CheckConstraint("CK_elsa_engine_event_target_Payload", "NOT `PayloadEscaped` OR `Payload` IS NOT NULL");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_journal",
                columns: table => new
                {
                    Partition = table.Column<int>(type: "int", nullable: false),
                    Position = table.Column<long>(type: "bigint", nullable: false),
                    Actor = table.Column<string>(type: "varchar(191)", maxLength: 191, nullable: false, collation: "utf8mb4_0900_bin"),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Entries = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    FirstSequence = table.Column<long>(type: "bigint", nullable: true),
                    LastSequence = table.Column<long>(type: "bigint", nullable: true),
                    EntryBytes = table.Column<long>(type: "bigint", nullable: true),
                    RecordedAt = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_journal", x => new { x.Partition, x.Position });
                    table.CheckConstraint("CK_elsa_engine_journal_EntryBytes", "`EntryBytes` > 0");
                    table.CheckConstraint("CK_elsa_engine_journal_FirstSequence", "`FirstSequence` > 0");
                    table.CheckConstraint("CK_elsa_engine_journal_LastSequence", "`LastSequence` BETWEEN `FirstSequence` AND 9007199254740991 AND `LastSequence` - `FirstSequence` < 2147483647");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_key_binding",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    KeyDigest = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    KeyBytes = table.Column<byte[]>(type: "longblob", nullable: false),
                    Actor = table.Column<string>(type: "varchar(191)", maxLength: 191, nullable: false, collation: "utf8mb4_0900_bin"),
                    Partition = table.Column<int>(type: "int", nullable: false),
                    Generation = table.Column<long>(type: "bigint", nullable: false),
                    Reference = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    ReuseAfter = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_key_binding", x => new { x.Tenant, x.KeyDigest });
                    table.UniqueConstraint("AK_elsa_engine_key_binding_Actor", x => x.Actor);
                    table.CheckConstraint("CK_elsa_engine_key_binding_Generation", "`Generation` > 0");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_key_receipt",
                columns: table => new
                {
                    Actor = table.Column<string>(type: "varchar(191)", maxLength: 191, nullable: false, collation: "utf8mb4_0900_bin"),
                    Operation = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Fingerprint = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Generation = table.Column<long>(type: "bigint", nullable: false),
                    Reference = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_key_receipt", x => new { x.Actor, x.Operation });
                    table.CheckConstraint("CK_elsa_engine_key_receipt_Generation", "`Generation` > 0");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_message",
                columns: table => new
                {
                    InboxScope = table.Column<long>(type: "bigint", nullable: false),
                    Id = table.Column<string>(type: "varchar(512)", maxLength: 512, nullable: false, collation: "utf8mb4_0900_bin"),
                    JobGeneration = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                    EventMatch = table.Column<byte[]>(type: "longblob", nullable: true),
                    Seq = table.Column<long>(type: "bigint AUTO_INCREMENT", nullable: false),
                    Partition = table.Column<int>(type: "int", nullable: false),
                    Target = table.Column<string>(type: "varchar(191)", maxLength: 191, nullable: false, collation: "utf8mb4_0900_bin"),
                    Kind = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Payload = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    Sender = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    Start = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    Due = table.Column<long>(type: "bigint", nullable: false),
                    Seen = table.Column<long>(type: "bigint", nullable: false),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    Trial = table.Column<long>(type: "bigint", nullable: false),
                    KeepUntil = table.Column<long>(type: "bigint", nullable: true),
                    Done = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    ReplyTo = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    KeptBy = table.Column<short>(type: "smallint", nullable: true),
                    ReleasedBy = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_message", x => new { x.Id, x.InboxScope });
                    table.UniqueConstraint("AK_elsa_engine_message_Seq", x => x.Seq);
                    table.CheckConstraint("CK_elsa_engine_message_KeptBy", "`KeptBy` IS NULL OR (`KeptBy` IN (0, 1) AND `Done`)");
                    table.CheckConstraint("CK_elsa_engine_message_ReleasedBy", "`ReleasedBy` IS NULL OR (`ReleasedBy` > 0 AND `InboxScope` IN (-4, -5))");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_node",
                columns: table => new
                {
                    Id = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_0900_bin"),
                    ReadableStoreSchema = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    ReadableMessageProtocol = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    ReadableJournalCodec = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    SeenAt = table.Column<long>(type: "bigint", nullable: false),
                    LeaseUntil = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_node", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_operator_receipt",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Operation = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Reference = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Until = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_operator_receipt", x => new { x.Tenant, x.Operation });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_park_skipped_event",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Key = table.Column<string>(type: "varchar(321)", maxLength: 321, nullable: false, collation: "utf8mb4_0900_bin"),
                    Wait = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_0900_bin"),
                    Event = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_park_skipped_event", x => new { x.Reference, x.Key, x.Wait, x.Event });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_partition",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    Owner = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    Epoch = table.Column<long>(type: "bigint", nullable: false),
                    WindowStart = table.Column<long>(type: "bigint", nullable: true),
                    WindowEnd = table.Column<long>(type: "bigint", nullable: true),
                    Position = table.Column<long>(type: "bigint", nullable: false),
                    Died = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Backlog = table.Column<int>(type: "int", nullable: false, defaultValue: 0)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_partition", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_playback_activity",
                columns: table => new
                {
                    Partition = table.Column<int>(type: "int", nullable: false),
                    Actor = table.Column<string>(type: "varchar(191)", maxLength: 191, nullable: false, collation: "utf8mb4_0900_bin"),
                    Activity = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Ordinal = table.Column<long>(type: "bigint", nullable: false),
                    Sequence = table.Column<long>(type: "bigint", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    CommitOrdinal = table.Column<int>(type: "int", nullable: false),
                    Observation = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    RecordedAt = table.Column<long>(type: "bigint", nullable: false),
                    Parent = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_playback_activity", x => new { x.Partition, x.Actor, x.Activity });
                    table.CheckConstraint("CK_elsa_engine_playback_activity_CommitOrdinal", "`CommitOrdinal` >= 0");
                    table.CheckConstraint("CK_elsa_engine_playback_activity_Ordinal", "`Ordinal` >= 0");
                    table.CheckConstraint("CK_elsa_engine_playback_activity_Revision", "`Revision` > 0");
                    table.CheckConstraint("CK_elsa_engine_playback_activity_Sequence", "`Sequence` > 0");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_playback_gap",
                columns: table => new
                {
                    Partition = table.Column<int>(type: "int", nullable: false),
                    Actor = table.Column<string>(type: "varchar(191)", maxLength: 191, nullable: false, collation: "utf8mb4_0900_bin"),
                    Sequence = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_playback_gap", x => new { x.Partition, x.Actor, x.Sequence });
                    table.CheckConstraint("CK_elsa_engine_playback_gap_Sequence", "`Sequence` > 0");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_playback_scope",
                columns: table => new
                {
                    Partition = table.Column<int>(type: "int", nullable: false),
                    Actor = table.Column<string>(type: "varchar(191)", maxLength: 191, nullable: false, collation: "utf8mb4_0900_bin"),
                    Scope = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Sequence = table.Column<long>(type: "bigint", nullable: false),
                    Ordinal = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_playback_scope", x => new { x.Partition, x.Actor, x.Scope, x.Sequence });
                    table.CheckConstraint("CK_elsa_engine_playback_scope_Ordinal", "`Ordinal` > 0");
                    table.CheckConstraint("CK_elsa_engine_playback_scope_Sequence", "`Sequence` > 0");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_prepared_start",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Tenant = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Actor = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Partition = table.Column<int>(type: "int", nullable: false),
                    Operation = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Fingerprint = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Executable = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    Deadline = table.Column<long>(type: "bigint", nullable: false),
                    FirstRevision = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_prepared_start", x => x.Reference);
                    table.CheckConstraint("CK_elsa_engine_prepared_start_Deadline", "`Deadline` > 0");
                    table.CheckConstraint("CK_elsa_engine_prepared_start_Fingerprint", "char_length(`Fingerprint`) = 67");
                    table.CheckConstraint("CK_elsa_engine_prepared_start_FirstRevision", "`FirstRevision` > 0");
                    table.CheckConstraint("CK_elsa_engine_prepared_start_Operation", "char_length(`Operation`) = 64");
                    table.CheckConstraint("CK_elsa_engine_prepared_start_Reference", "char_length(`Reference`) = 64");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_prepared_wait_receipt",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Operation = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Request = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Cohort = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Count = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_prepared_wait_receipt", x => new { x.Tenant, x.Operation });
                    table.CheckConstraint("CK_elsa_engine_prepared_wait_receipt_Cohort", "char_length(`Cohort`) = 64");
                    table.CheckConstraint("CK_elsa_engine_prepared_wait_receipt_Count", "`Count` BETWEEN 0 AND 10000");
                    table.CheckConstraint("CK_elsa_engine_prepared_wait_receipt_Operation", "char_length(`Operation`) = 64");
                    table.CheckConstraint("CK_elsa_engine_prepared_wait_receipt_Request", "char_length(`Request`) = 64");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_protected_timed_job",
                columns: table => new
                {
                    Id = table.Column<string>(type: "varchar(512)", maxLength: 512, nullable: false, collation: "utf8mb4_0900_bin"),
                    InboxScope = table.Column<long>(type: "bigint", nullable: false),
                    Actor = table.Column<string>(type: "varchar(191)", maxLength: 191, nullable: false, collation: "utf8mb4_0900_bin")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_protected_timed_job", x => new { x.Id, x.InboxScope });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_public_event_host",
                columns: table => new
                {
                    Singleton = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    ActorType = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    ProtectsStarts = table.Column<bool>(type: "tinyint(1)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_public_event_host", x => x.Singleton);
                    table.CheckConstraint("CK_elsa_engine_public_event_host_Singleton", "`Singleton` = true");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_recorded_value",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Reference = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Ordinal = table.Column<int>(type: "int", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Key = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    ActivityExecution = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    RecordedAt = table.Column<long>(type: "bigint", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    Size = table.Column<int>(type: "int", nullable: false),
                    ExpiresAt = table.Column<long>(type: "bigint", nullable: true),
                    Payload = table.Column<byte[]>(type: "longblob", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_recorded_value", x => new { x.Tenant, x.Reference, x.Revision, x.Ordinal });
                    table.CheckConstraint("CK_elsa_engine_recorded_value_Ordinal", "`Ordinal` > 0");
                    table.CheckConstraint("CK_elsa_engine_recorded_value_Revision", "`Revision` > 0");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_recorded_value_read",
                columns: table => new
                {
                    Id = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false, collation: "utf8mb4_0900_bin"),
                    Tenant = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Reference = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Ordinal = table.Column<int>(type: "int", nullable: false),
                    ReadAt = table.Column<long>(type: "bigint", nullable: false),
                    Subject = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Correlation = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_recorded_value_read", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_reference_issuer",
                columns: table => new
                {
                    Singleton = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Key = table.Column<byte[]>(type: "longblob", nullable: false),
                    PartitionCount = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_reference_issuer", x => x.Singleton);
                    table.CheckConstraint("CK_elsa_engine_reference_issuer_PartitionCount", "`PartitionCount` > 0");
                    table.CheckConstraint("CK_elsa_engine_reference_issuer_Singleton", "`Singleton` = true");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_retention_policy",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    ActorType = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    FinishedTicks = table.Column<long>(type: "bigint", nullable: true),
                    CancelledTicks = table.Column<long>(type: "bigint", nullable: true),
                    FaultedTicks = table.Column<long>(type: "bigint", nullable: true),
                    Authentication = table.Column<byte[]>(type: "longblob", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_retention_policy", x => x.Tenant);
                    table.CheckConstraint("CK_elsa_engine_retention_policy_ActorType", "char_length(`ActorType`) BETWEEN 1 AND 1538");
                    table.CheckConstraint("CK_elsa_engine_retention_policy_Authentication", "length(`Authentication`) = 32");
                    table.CheckConstraint("CK_elsa_engine_retention_policy_CancelledTicks", "`CancelledTicks` >= 0");
                    table.CheckConstraint("CK_elsa_engine_retention_policy_FaultedTicks", "`FaultedTicks` >= 0");
                    table.CheckConstraint("CK_elsa_engine_retention_policy_FinishedTicks", "`FinishedTicks` >= 0");
                    table.CheckConstraint("CK_elsa_engine_retention_policy_Revision", "`Revision` > 0");
                    table.CheckConstraint("CK_elsa_engine_retention_policy_Tenant", "char_length(`Tenant`) BETWEEN 1 AND 64 AND NOT regexp_like(`Tenant`, '[^a-z0-9-]', 'c')");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_root",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Tenant = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Actor = table.Column<string>(type: "varchar(191)", maxLength: 191, nullable: false, collation: "utf8mb4_0900_bin"),
                    Partition = table.Column<int>(type: "int", nullable: false),
                    Creation = table.Column<long>(type: "bigint", nullable: false),
                    Creator = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    FirstRevision = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    Fingerprint = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Executable = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true, collation: "utf8mb4_0900_bin")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_root", x => x.Reference);
                    table.CheckConstraint("CK_elsa_engine_root_FirstRevision", "`FirstRevision` > 0");
                    table.CheckConstraint("CK_elsa_engine_root_Tenant", "char_length(`Tenant`) BETWEEN 1 AND 64 AND NOT regexp_like(`Tenant`, '[^a-z0-9-]', 'c')");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_root_response",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    ResponseKey = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    CapturedAt = table.Column<long>(type: "bigint", nullable: false),
                    Present = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Payload = table.Column<byte[]>(type: "longblob", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_root_response", x => x.Reference);
                    table.CheckConstraint("CK_elsa_engine_root_response_Payload", "octet_length(`Payload`) <= 16728064 AND (`Present` OR `Payload` IS NULL)");
                    table.CheckConstraint("CK_elsa_engine_root_response_ResponseKey", "char_length(`ResponseKey`) = 64");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_schedule",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Key = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_0900_bin"),
                    Definition = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_0900_bin"),
                    Reference = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    ActorType = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_schedule", x => new { x.Tenant, x.Key });
                    table.UniqueConstraint("AK_elsa_engine_schedule_Reference", x => x.Reference);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_schedule_control",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Key = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_0900_bin"),
                    Definition = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    ActorType = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Kind = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Fingerprint = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Reference = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_schedule_control", x => new { x.Tenant, x.Key });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_schedule_lineage",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Tenant = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    RootReference = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Retired = table.Column<bool>(type: "tinyint(1)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_schedule_lineage", x => x.Reference);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_schedule_owner_mode",
                columns: table => new
                {
                    Singleton = table.Column<int>(type: "int", nullable: false),
                    ScheduleActor = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_schedule_owner_mode", x => x.Singleton);
                    table.CheckConstraint("CK_elsa_engine_schedule_owner_mode_Singleton", "`Singleton` = 1");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_start_receipt",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Operation = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Reference = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Until = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_start_receipt", x => new { x.Tenant, x.Operation });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_store_version",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    StoreSchema = table.Column<int>(type: "int", nullable: false),
                    MessageProtocol = table.Column<int>(type: "int", nullable: false),
                    JournalCodec = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_store_version", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_subscription",
                columns: table => new
                {
                    Key = table.Column<string>(type: "varchar(321)", maxLength: 321, nullable: false, collation: "utf8mb4_0900_bin"),
                    Actor = table.Column<string>(type: "varchar(191)", maxLength: 191, nullable: false, collation: "utf8mb4_0900_bin"),
                    Wait = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_0900_bin"),
                    Partition = table.Column<int>(type: "int", nullable: false),
                    Start = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    Tenant = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true, collation: "utf8mb4_0900_bin"),
                    Registration = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    RetainFrom = table.Column<long>(type: "bigint", nullable: true),
                    CatchAfter = table.Column<long>(type: "bigint", nullable: true),
                    CatchThrough = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_subscription", x => new { x.Key, x.Actor, x.Wait });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_worker_assignment",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Partition = table.Column<int>(type: "int", nullable: false),
                    Actor = table.Column<string>(type: "varchar(191)", maxLength: 191, nullable: false, collation: "utf8mb4_0900_bin"),
                    Creation = table.Column<long>(type: "bigint", nullable: false),
                    Generation = table.Column<long>(type: "bigint", nullable: false),
                    JobKey = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Deadline = table.Column<long>(type: "bigint", nullable: false),
                    OriginPartition = table.Column<int>(type: "int", nullable: false),
                    OriginActor = table.Column<string>(type: "varchar(191)", maxLength: 191, nullable: false, collation: "utf8mb4_0900_bin"),
                    OriginCreation = table.Column<long>(type: "bigint", nullable: false),
                    Slot = table.Column<int>(type: "int", nullable: true),
                    Worker = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    Attempt = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    LeaseUntil = table.Column<long>(type: "bigint", nullable: true),
                    AttemptNumber = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    FailedAttempts = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    AvailableAt = table.Column<long>(type: "bigint", nullable: true),
                    Pool = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, defaultValue: "default", collation: "utf8mb4_0900_bin"),
                    EnteredAt = table.Column<long>(type: "bigint", nullable: true),
                    ReceiptUntil = table.Column<long>(type: "bigint", nullable: true),
                    ReceiptResult = table.Column<byte[]>(type: "longblob", nullable: true),
                    PendingResult = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    HasPendingResult = table.Column<bool>(type: "tinyint(1)", nullable: false, computedColumnSql: "`PendingResult` IS NOT NULL")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_worker_assignment", x => new { x.Tenant, x.Partition, x.Actor, x.Creation, x.Generation });
                    table.CheckConstraint("CK_elsa_engine_worker_assignment_Assignment", "(`ReceiptUntil` IS NULL AND `ReceiptResult` IS NULL AND\n  ((`Slot` IS NULL AND `Worker` IS NULL AND `Attempt` IS NULL AND `LeaseUntil` IS NULL AND `EnteredAt` IS NULL) OR\n   (`Slot` IS NOT NULL AND `Worker` IS NOT NULL AND `Attempt` IS NOT NULL AND `LeaseUntil` IS NOT NULL AND `AttemptNumber` > 0))) OR\n(`ReceiptUntil` IS NOT NULL AND length(`ReceiptResult`) = 32 AND `ReceiptResult` IS NOT NULL AND `Slot` IS NULL AND\n  `Worker` IS NOT NULL AND `Attempt` IS NOT NULL AND `LeaseUntil` IS NULL AND `EnteredAt` IS NOT NULL AND `AttemptNumber` > 0)");
                    table.CheckConstraint("CK_elsa_engine_worker_assignment_AvailableAt", "`AvailableAt` IS NULL OR (`Slot` IS NULL AND `ReceiptUntil` IS NULL)");
                    table.CheckConstraint("CK_elsa_engine_worker_assignment_Creation", "`Creation` > 0 AND `OriginCreation` > 0");
                    table.CheckConstraint("CK_elsa_engine_worker_assignment_Deadline", "`Deadline` > 0");
                    table.CheckConstraint("CK_elsa_engine_worker_assignment_Generation", "`Generation` >= 0 AND `AttemptNumber` >= 0 AND `FailedAttempts` >= 0");
                    table.CheckConstraint("CK_elsa_engine_worker_assignment_Pending", "`PendingResult` IS NULL OR (`ReceiptUntil` IS NULL AND `Slot` IS NOT NULL AND `EnteredAt` IS NOT NULL)");
                    table.CheckConstraint("CK_elsa_engine_worker_assignment_Slot", "`Slot` > 0");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_engine_workflow_output",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Reference = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    CapturedAt = table.Column<long>(type: "bigint", nullable: false),
                    Names = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    Output = table.Column<byte[]>(type: "longblob", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_workflow_output", x => new { x.Tenant, x.Reference });
                    table.CheckConstraint("CK_elsa_engine_workflow_output_Names", "octet_length(`Names`) <= 16752640");
                    table.CheckConstraint("CK_elsa_engine_workflow_output_Output", "octet_length(`Output`) <= 16752640");
                    table.CheckConstraint("CK_elsa_engine_workflow_output_Revision", "`Revision` > 0");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.InsertData(
                table: "elsa_engine_schedule_owner_mode",
                columns: new[] { "Singleton", "ScheduleActor" },
                values: new object[] { 1, null });

            migrationBuilder.InsertData(
                table: "elsa_engine_store_version",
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
                name: "IX_elsa_engine_actor_KeepUntil",
                table: "elsa_engine_actor",
                column: "KeepUntil");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_actor_Parent",
                table: "elsa_engine_actor",
                column: "Parent");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_actor_list_Correlation",
                table: "elsa_engine_actor_list",
                columns: new[] { "Tenant", "CorrelationKey", "SortAt", "Reference" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_actor_list_Definition",
                table: "elsa_engine_actor_list",
                columns: new[] { "Tenant", "DefinitionKey", "SortAt", "Reference" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_actor_list_Status",
                table: "elsa_engine_actor_list",
                columns: new[] { "Tenant", "Status", "SortAt", "Reference" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_actor_list_Time",
                table: "elsa_engine_actor_list",
                columns: new[] { "Tenant", "SortAt", "Reference" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_authored_event_transfer_Page",
                table: "elsa_engine_authored_event_transfer",
                columns: new[] { "CommittedAt", "Occurrence" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_direct_receipt_Until",
                table: "elsa_engine_direct_receipt",
                column: "Until");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_event_dispatch_Ticket",
                table: "elsa_engine_event_dispatch",
                column: "Ticket",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_event_publication_Cleanup",
                table: "elsa_engine_event_publication",
                columns: new[] { "CleanupAt", "Ordinal" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_event_publication_Operation",
                table: "elsa_engine_event_publication",
                columns: new[] { "Tenant", "Key", "Operation", "Incarnation" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_event_publication_Replay",
                table: "elsa_engine_event_publication",
                columns: new[] { "Tenant", "Key", "Operation", "HasReceipt" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_event_publication_Retained",
                table: "elsa_engine_event_publication",
                columns: new[] { "Tenant", "Key", "Ordinal" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_event_start_page_Slot",
                table: "elsa_engine_event_start_page",
                columns: new[] { "Tenant", "Slot", "Revision" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_event_start_registration_Match",
                table: "elsa_engine_event_start_registration",
                columns: new[] { "Tenant", "Key", "Slot" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_event_start_target_Pending",
                table: "elsa_engine_event_start_target",
                columns: new[] { "Reference", "Tenant", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_event_start_target_Receipt",
                table: "elsa_engine_event_start_target",
                columns: new[] { "Tenant", "ReceiptUntil", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_event_start_target_Reference",
                table: "elsa_engine_event_start_target",
                column: "Reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_event_start_target_Scan",
                table: "elsa_engine_event_start_target",
                columns: new[] { "Reference", "Tenant", "Ordinal" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_event_start_target_SlotPending",
                table: "elsa_engine_event_start_target",
                columns: new[] { "Reference", "Tenant", "Slot", "Revision" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_event_start_target_Tenant_Id",
                table: "elsa_engine_event_start_target",
                columns: new[] { "Tenant", "Id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_event_start_wait_CatchUp",
                table: "elsa_engine_event_start_wait",
                column: "CatchThrough");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_event_target_Pending",
                table: "elsa_engine_event_target",
                columns: new[] { "Reference", "Tenant", "Publication", "Wait" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_event_target_Reference",
                table: "elsa_engine_event_target",
                column: "Reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_journal_Partition_Actor_LastSequence",
                table: "elsa_engine_journal",
                columns: new[] { "Partition", "Actor", "LastSequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_key_binding_Reference",
                table: "elsa_engine_key_binding",
                column: "Reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_message_CohortGroups",
                table: "elsa_engine_message",
                columns: new[] { "Done", "InboxScope", "Partition", "Seen", "Due", "Seq", "Target" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_message_Jobs",
                table: "elsa_engine_message",
                columns: new[] { "InboxScope", "Partition", "Target", "JobGeneration" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_message_KeepUntil",
                table: "elsa_engine_message",
                columns: new[] { "Done", "KeptBy", "KeepUntil" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_message_Kept",
                table: "elsa_engine_message",
                columns: new[] { "Partition", "Target", "KeptBy", "Seq" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_message_Partition_Due",
                table: "elsa_engine_message",
                columns: new[] { "Done", "Partition", "Due" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_message_Partition_Seq",
                table: "elsa_engine_message",
                columns: new[] { "Partition", "Seq" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_message_Partition_Target_Seq",
                table: "elsa_engine_message",
                columns: new[] { "Done", "Partition", "Target", "Seq" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_message_Pending",
                table: "elsa_engine_message",
                columns: new[] { "InboxScope", "Done", "Partition", "Target", "Seq", "Due" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_message_Released",
                table: "elsa_engine_message",
                columns: new[] { "Done", "Partition", "Target", "ReleasedBy", "Seq" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_message_Self",
                table: "elsa_engine_message",
                columns: new[] { "InboxScope", "Partition", "Target", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_operator_receipt_Until",
                table: "elsa_engine_operator_receipt",
                column: "Until");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_playback_activity_Partition_Actor_Ordinal",
                table: "elsa_engine_playback_activity",
                columns: new[] { "Partition", "Actor", "Ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_playback_activity_Partition_Actor_Sequence",
                table: "elsa_engine_playback_activity",
                columns: new[] { "Partition", "Actor", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_playback_scope_Partition_Actor_Scope_Ordinal",
                table: "elsa_engine_playback_scope",
                columns: new[] { "Partition", "Actor", "Scope", "Ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_prepared_start_Deadline",
                table: "elsa_engine_prepared_start",
                columns: new[] { "Tenant", "Deadline", "Reference" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_protected_timed_job_Actor",
                table: "elsa_engine_protected_timed_job",
                column: "Actor");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_recorded_value_Expiry",
                table: "elsa_engine_recorded_value",
                columns: new[] { "Tenant", "ExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_recorded_value_read_Value",
                table: "elsa_engine_recorded_value_read",
                columns: new[] { "Tenant", "Reference", "Revision", "Ordinal" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_root_Actor_Creation",
                table: "elsa_engine_root",
                columns: new[] { "Actor", "Creation" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_root_Executable",
                table: "elsa_engine_root",
                columns: new[] { "Tenant", "Executable" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_schedule_Definition",
                table: "elsa_engine_schedule",
                columns: new[] { "Tenant", "Definition", "Key" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_schedule_lineage_Cohort",
                table: "elsa_engine_schedule_lineage",
                columns: new[] { "Tenant", "RootReference", "Retired" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_start_receipt_Until",
                table: "elsa_engine_start_receipt",
                column: "Until");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_subscription_Actor",
                table: "elsa_engine_subscription",
                column: "Actor");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_subscription_CatchUp",
                table: "elsa_engine_subscription",
                column: "CatchThrough");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_worker_assignment_OriginSlot",
                table: "elsa_engine_worker_assignment",
                columns: new[] { "Tenant", "OriginPartition", "OriginActor", "OriginCreation", "Slot" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_worker_assignment_PendingResult",
                table: "elsa_engine_worker_assignment",
                columns: new[] { "HasPendingResult", "Partition", "Tenant", "Actor", "Creation", "Generation" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_worker_assignment_Queued",
                table: "elsa_engine_worker_assignment",
                columns: new[] { "Slot", "ReceiptUntil", "Tenant", "Pool", "Partition", "Actor", "Creation", "Generation" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_worker_assignment_ReceiptDue",
                table: "elsa_engine_worker_assignment",
                columns: new[] { "Tenant", "ReceiptUntil" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "__ElsaDatabaseIdentity_ElsaActorFoundation");

            migrationBuilder.DropTable(
                name: "__ElsaSchemaFinalization_ElsaActorFoundation");

            migrationBuilder.DropTable(
                name: "elsa_engine_actor");

            migrationBuilder.DropTable(
                name: "elsa_engine_actor_list");

            migrationBuilder.DropTable(
                name: "elsa_engine_authored_event_host");

            migrationBuilder.DropTable(
                name: "elsa_engine_authored_event_transfer");

            migrationBuilder.DropTable(
                name: "elsa_engine_child_cascade");

            migrationBuilder.DropTable(
                name: "elsa_engine_direct_receipt");

            migrationBuilder.DropTable(
                name: "elsa_engine_event_dispatch");

            migrationBuilder.DropTable(
                name: "elsa_engine_event_horizon");

            migrationBuilder.DropTable(
                name: "elsa_engine_event_live_receipt");

            migrationBuilder.DropTable(
                name: "elsa_engine_event_publication");

            migrationBuilder.DropTable(
                name: "elsa_engine_event_start_page");

            migrationBuilder.DropTable(
                name: "elsa_engine_event_start_registration");

            migrationBuilder.DropTable(
                name: "elsa_engine_event_start_slot");

            migrationBuilder.DropTable(
                name: "elsa_engine_event_start_target");

            migrationBuilder.DropTable(
                name: "elsa_engine_event_start_wait");

            migrationBuilder.DropTable(
                name: "elsa_engine_event_target");

            migrationBuilder.DropTable(
                name: "elsa_engine_journal");

            migrationBuilder.DropTable(
                name: "elsa_engine_key_binding");

            migrationBuilder.DropTable(
                name: "elsa_engine_key_receipt");

            migrationBuilder.DropTable(
                name: "elsa_engine_message");

            migrationBuilder.DropTable(
                name: "elsa_engine_node");

            migrationBuilder.DropTable(
                name: "elsa_engine_operator_receipt");

            migrationBuilder.DropTable(
                name: "elsa_engine_park_skipped_event");

            migrationBuilder.DropTable(
                name: "elsa_engine_partition");

            migrationBuilder.DropTable(
                name: "elsa_engine_playback_activity");

            migrationBuilder.DropTable(
                name: "elsa_engine_playback_gap");

            migrationBuilder.DropTable(
                name: "elsa_engine_playback_scope");

            migrationBuilder.DropTable(
                name: "elsa_engine_prepared_start");

            migrationBuilder.DropTable(
                name: "elsa_engine_prepared_wait_receipt");

            migrationBuilder.DropTable(
                name: "elsa_engine_protected_timed_job");

            migrationBuilder.DropTable(
                name: "elsa_engine_public_event_host");

            migrationBuilder.DropTable(
                name: "elsa_engine_recorded_value");

            migrationBuilder.DropTable(
                name: "elsa_engine_recorded_value_read");

            migrationBuilder.DropTable(
                name: "elsa_engine_reference_issuer");

            migrationBuilder.DropTable(
                name: "elsa_engine_retention_policy");

            migrationBuilder.DropTable(
                name: "elsa_engine_root");

            migrationBuilder.DropTable(
                name: "elsa_engine_root_response");

            migrationBuilder.DropTable(
                name: "elsa_engine_schedule");

            migrationBuilder.DropTable(
                name: "elsa_engine_schedule_control");

            migrationBuilder.DropTable(
                name: "elsa_engine_schedule_lineage");

            migrationBuilder.DropTable(
                name: "elsa_engine_schedule_owner_mode");

            migrationBuilder.DropTable(
                name: "elsa_engine_start_receipt");

            migrationBuilder.DropTable(
                name: "elsa_engine_store_version");

            migrationBuilder.DropTable(
                name: "elsa_engine_subscription");

            migrationBuilder.DropTable(
                name: "elsa_engine_worker_assignment");

            migrationBuilder.DropTable(
                name: "elsa_engine_workflow_output");
        }
    }
}
