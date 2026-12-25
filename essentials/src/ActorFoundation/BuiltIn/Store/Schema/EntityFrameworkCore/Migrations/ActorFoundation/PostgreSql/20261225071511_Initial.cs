using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Migrations.ActorFoundation.PostgreSql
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
                    Id = table.Column<int>(type: "integer", nullable: false),
                    DatabaseIdentity = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK___ElsaDatabaseIdentity_ElsaActorFoundation", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "__ElsaSchemaFinalization_ElsaActorFoundation",
                columns: table => new
                {
                    Family = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false, collation: "C"),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, collation: "C"),
                    DatabaseIdentity = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    FinalizedVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, collation: "C"),
                    IntentJson = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    HoldsJson = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    HistoryJson = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    FinishJson = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    FinishHistoryJson = table.Column<string>(type: "text", nullable: false, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK___ElsaSchemaFinalization_ElsaActorFoundation", x => x.Family);
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_actor",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(191)", maxLength: 191, nullable: false, collation: "C"),
                    Partition = table.Column<int>(type: "integer", nullable: false),
                    Model = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Definition = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Jobs = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    NextJobGeneration = table.Column<long>(type: "bigint", nullable: true),
                    CustomHandles = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Parent = table.Column<string>(type: "character varying(191)", maxLength: 191, nullable: true, collation: "C"),
                    Fault = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    History = table.Column<int>(type: "integer", nullable: false),
                    Suspended = table.Column<bool>(type: "boolean", nullable: false),
                    Children = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    StateVersion = table.Column<int>(type: "integer", nullable: false),
                    Retired = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    KeepUntil = table.Column<long>(type: "bigint", nullable: true),
                    Reference = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    Tenant = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    Header = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    WriteRevision = table.Column<long>(type: "bigint", nullable: true),
                    TerminalRevision = table.Column<long>(type: "bigint", nullable: true),
                    TerminalAt = table.Column<long>(type: "bigint", nullable: true),
                    StateWire = table.Column<byte[]>(type: "bytea", nullable: true),
                    ParkAt = table.Column<long>(type: "bigint", nullable: true),
                    ParkRevision = table.Column<long>(type: "bigint", nullable: true),
                    ParkGeneration = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                    ParkJobResult = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    ParkLiveJob = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    ParkClearing = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    ParkClearingKind = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    ParkCleared = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_actor", x => x.Id);
                    table.CheckConstraint("CK_elsa_engine_actor_ParkClearing", "(\"ParkClearing\" IS NULL) = (\"ParkCleared\" IS NULL) AND (\"ParkClearing\" IS NULL) = (\"ParkClearingKind\" IS NULL) AND (\"ParkClearing\" IS NULL OR \"Status\" = 2 AND \"ParkAt\" IS NOT NULL AND \"ParkCleared\" > 0 AND \"ParkClearingKind\" IN ('kernel.terminate', 'kernel.delete'))");
                    table.CheckConstraint("CK_elsa_engine_actor_ParkGeneration", "\"ParkGeneration\" >= 0");
                    table.CheckConstraint("CK_elsa_engine_actor_ParkRevision", "\"ParkRevision\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_actor_list",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    EndedAt = table.Column<long>(type: "bigint", nullable: true),
                    Type = table.Column<string>(type: "jsonb", nullable: false),
                    Labels = table.Column<string>(type: "jsonb", nullable: false),
                    TerminalRevision = table.Column<long>(type: "bigint", nullable: true),
                    ParkAt = table.Column<long>(type: "bigint", nullable: true),
                    ParkFault = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    ParkRevision = table.Column<long>(type: "bigint", nullable: true),
                    ParkResolution = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    SortAt = table.Column<long>(type: "bigint", nullable: false),
                    DefinitionKey = table.Column<byte[]>(type: "bytea", maxLength: 32, nullable: true),
                    CorrelationKey = table.Column<byte[]>(type: "bytea", maxLength: 32, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_actor_list", x => new { x.Tenant, x.Reference });
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_authored_event_host",
                columns: table => new
                {
                    Singleton = table.Column<bool>(type: "boolean", nullable: false),
                    Tenant = table.Column<string>(type: "text", nullable: true, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_authored_event_host", x => x.Singleton);
                    table.CheckConstraint("CK_elsa_engine_authored_event_host_Singleton", "\"Singleton\" = true");
                    table.CheckConstraint("CK_elsa_engine_authored_event_host_Tenant", "length(\"Tenant\") BETWEEN 1 AND 64");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_authored_event_transfer",
                columns: table => new
                {
                    Occurrence = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Publisher = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Partition = table.Column<int>(type: "integer", nullable: false),
                    EventName = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Payload = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    PayloadEscaped = table.Column<bool>(type: "boolean", nullable: false),
                    CommittedAt = table.Column<long>(type: "bigint", nullable: false),
                    Fingerprint = table.Column<string>(type: "text", nullable: false, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_authored_event_transfer", x => x.Occurrence);
                    table.CheckConstraint("CK_elsa_engine_authored_event_transfer_CommittedAt", "\"CommittedAt\" > 0");
                    table.CheckConstraint("CK_elsa_engine_authored_event_transfer_EventName", "octet_length(\"EventName\") BETWEEN 1 AND 256");
                    table.CheckConstraint("CK_elsa_engine_authored_event_transfer_Fingerprint", "length(\"Fingerprint\") = 64");
                    table.CheckConstraint("CK_elsa_engine_authored_event_transfer_Occurrence", "length(\"Occurrence\") = 64");
                    table.CheckConstraint("CK_elsa_engine_authored_event_transfer_Partition", "\"Partition\" >= 0");
                    table.CheckConstraint("CK_elsa_engine_authored_event_transfer_Payload", "octet_length(\"Payload\") <= 16621568");
                    table.CheckConstraint("CK_elsa_engine_authored_event_transfer_PayloadEscaped", "\"PayloadEscaped\" IN (false, true) AND (NOT \"PayloadEscaped\" OR \"Payload\" IS NOT NULL)");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_child_cascade",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Jobs = table.Column<string>(type: "jsonb", nullable: true),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Cursor = table.Column<int>(type: "integer", nullable: false),
                    Children = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_child_cascade", x => x.Reference);
                    table.CheckConstraint("CK_elsa_engine_child_cascade_Children", "\"Cursor\" < jsonb_array_length(\"Children\") + coalesce(jsonb_array_length(\"Jobs\"->'Entries'), 0)");
                    table.CheckConstraint("CK_elsa_engine_child_cascade_Cursor", "\"Cursor\" > 0");
                    table.CheckConstraint("CK_elsa_engine_child_cascade_Jobs", "\"Jobs\" IS NULL OR coalesce(jsonb_array_length(\"Jobs\"->'Entries') > 0, false)");
                    table.CheckConstraint("CK_elsa_engine_child_cascade_Revision", "\"Revision\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_direct_receipt",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Operation = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Until = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_direct_receipt", x => new { x.Reference, x.Operation });
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_event_dispatch",
                columns: table => new
                {
                    Occurrence = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Ticket = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false, collation: "C"),
                    Target = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Partition = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    LiveThroughActor = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    LiveThroughWait = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    LiveComplete = table.Column<bool>(type: "boolean", nullable: false),
                    StartThrough = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    StartsComplete = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_event_dispatch", x => x.Occurrence);
                    table.CheckConstraint("CK_elsa_engine_event_dispatch_LiveThrough", "(\"LiveThroughActor\" IS NULL) = (\"LiveThroughWait\" IS NULL)");
                    table.CheckConstraint("CK_elsa_engine_event_dispatch_Order", "\"LiveComplete\" OR (\"StartThrough\" IS NULL AND NOT \"StartsComplete\")");
                    table.CheckConstraint("CK_elsa_engine_event_dispatch_Partition", "\"Partition\" >= 0");
                    table.CheckConstraint("CK_elsa_engine_event_dispatch_Status", "\"Status\" IN (0, 1, 2)");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_event_horizon",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Through = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_event_horizon", x => x.Tenant);
                    table.CheckConstraint("CK_elsa_engine_event_horizon_Through", "\"Through\" >= 0");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_event_live_receipt",
                columns: table => new
                {
                    Occurrence = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Delivery = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_event_live_receipt", x => new { x.Occurrence, x.Delivery });
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_event_publication",
                columns: table => new
                {
                    Ordinal = table.Column<long>(type: "bigserial", nullable: false),
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Key = table.Column<string>(type: "character varying(321)", maxLength: 321, nullable: false, collation: "C"),
                    Operation = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Incarnation = table.Column<string>(type: "character varying(36)", maxLength: 36, nullable: false, collation: "C"),
                    Occurrence = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    EventId = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Payload = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    PayloadEscaped = table.Column<bool>(type: "boolean", nullable: false),
                    ReceiptUntil = table.Column<long>(type: "bigint", nullable: true),
                    KeepUntil = table.Column<long>(type: "bigint", nullable: true),
                    CleanupAt = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_event_publication", x => x.Ordinal);
                    table.UniqueConstraint("AK_elsa_engine_event_publication_Occurrence", x => x.Occurrence);
                    table.CheckConstraint("CK_elsa_engine_event_publication_Payload", "NOT \"PayloadEscaped\" OR \"Payload\" IS NOT NULL");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_event_start_page",
                columns: table => new
                {
                    Occurrence = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Slot = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                    Node = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Authority = table.Column<string>(type: "text", nullable: false, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_event_start_page", x => new { x.Occurrence, x.Slot, x.Node });
                    table.CheckConstraint("CK_elsa_engine_event_start_page_Revision", "\"Revision\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_event_start_registration",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Slot = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                    Ordinal = table.Column<int>(type: "integer", nullable: false),
                    Node = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                    Key = table.Column<string>(type: "character varying(321)", maxLength: 321, nullable: false, collation: "C"),
                    Authority = table.Column<string>(type: "text", nullable: false, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_event_start_registration", x => new { x.Tenant, x.Slot, x.Ordinal });
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_event_start_slot",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Slot = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Fingerprint = table.Column<string>(type: "text", nullable: false, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_event_start_slot", x => new { x.Tenant, x.Slot });
                    table.CheckConstraint("CK_elsa_engine_event_start_slot_Revision", "\"Revision\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_event_start_target",
                columns: table => new
                {
                    Ordinal = table.Column<long>(type: "bigserial", nullable: false),
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Slot = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                    Node = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    EventId = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Authority = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    Payload = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    Reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true, collation: "C"),
                    Intent = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    BirthFingerprint = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    ReceiptUntil = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_event_start_target", x => x.Ordinal);
                    table.CheckConstraint("CK_elsa_engine_event_start_target_Ordinal", "\"Ordinal\" > 0");
                    table.CheckConstraint("CK_elsa_engine_event_start_target_ReceiptUntil", "\"ReceiptUntil\" >= 0");
                    table.CheckConstraint("CK_elsa_engine_event_start_target_Revision", "\"Revision\" > 0");
                    table.CheckConstraint("CK_elsa_engine_event_start_target_State", "(\"Reference\" IS NULL AND \"Authority\" IS NOT NULL AND \"Intent\" IS NULL AND \"BirthFingerprint\" IS NULL) OR (\"Reference\" IS NOT NULL AND \"Authority\" IS NULL AND \"Payload\" IS NULL AND \"Intent\" IS NOT NULL AND \"BirthFingerprint\" IS NOT NULL)");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_event_start_wait",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Key = table.Column<string>(type: "character varying(321)", maxLength: 321, nullable: false, collation: "C"),
                    Wait = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                    Incarnation = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Start = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    RetainFrom = table.Column<long>(type: "bigint", nullable: false),
                    CatchAfter = table.Column<long>(type: "bigint", nullable: false),
                    CatchThrough = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_event_start_wait", x => new { x.Tenant, x.Key, x.Wait });
                    table.CheckConstraint("CK_elsa_engine_event_start_wait_CatchUp", "\"CatchAfter\" <= \"CatchThrough\"");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_event_target",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Publication = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Registration = table.Column<string>(type: "character varying(36)", maxLength: 36, nullable: false, collation: "C"),
                    Key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Wait = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                    EventId = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Start = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Payload = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    PayloadEscaped = table.Column<bool>(type: "boolean", nullable: false),
                    Reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_event_target", x => new { x.Tenant, x.Publication, x.Registration });
                    table.CheckConstraint("CK_elsa_engine_event_target_Payload", "NOT \"PayloadEscaped\" OR \"Payload\" IS NOT NULL");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_journal",
                columns: table => new
                {
                    Partition = table.Column<int>(type: "integer", nullable: false),
                    Position = table.Column<long>(type: "bigint", nullable: false),
                    Actor = table.Column<string>(type: "character varying(191)", maxLength: 191, nullable: false, collation: "C"),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Entries = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    FirstSequence = table.Column<long>(type: "bigint", nullable: true),
                    LastSequence = table.Column<long>(type: "bigint", nullable: true),
                    EntryBytes = table.Column<long>(type: "bigint", nullable: true),
                    RecordedAt = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_journal", x => new { x.Partition, x.Position });
                    table.CheckConstraint("CK_elsa_engine_journal_EntryBytes", "\"EntryBytes\" > 0");
                    table.CheckConstraint("CK_elsa_engine_journal_FirstSequence", "\"FirstSequence\" > 0");
                    table.CheckConstraint("CK_elsa_engine_journal_LastSequence", "\"LastSequence\" BETWEEN \"FirstSequence\" AND 9007199254740991 AND \"LastSequence\" - \"FirstSequence\" < 2147483647");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_key_binding",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    KeyDigest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    KeyBytes = table.Column<byte[]>(type: "bytea", nullable: false),
                    Actor = table.Column<string>(type: "character varying(191)", maxLength: 191, nullable: false, collation: "C"),
                    Partition = table.Column<int>(type: "integer", nullable: false),
                    Generation = table.Column<long>(type: "bigint", nullable: false),
                    Reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    ReuseAfter = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_key_binding", x => new { x.Tenant, x.KeyDigest });
                    table.UniqueConstraint("AK_elsa_engine_key_binding_Actor", x => x.Actor);
                    table.CheckConstraint("CK_elsa_engine_key_binding_Generation", "\"Generation\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_key_receipt",
                columns: table => new
                {
                    Actor = table.Column<string>(type: "character varying(191)", maxLength: 191, nullable: false, collation: "C"),
                    Operation = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Fingerprint = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Generation = table.Column<long>(type: "bigint", nullable: false),
                    Reference = table.Column<string>(type: "text", nullable: false, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_key_receipt", x => new { x.Actor, x.Operation });
                    table.CheckConstraint("CK_elsa_engine_key_receipt_Generation", "\"Generation\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_message",
                columns: table => new
                {
                    InboxScope = table.Column<long>(type: "bigint", nullable: false),
                    Id = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false, collation: "C"),
                    JobGeneration = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                    EventMatch = table.Column<byte[]>(type: "bytea", nullable: true),
                    Seq = table.Column<long>(type: "bigserial", nullable: false),
                    Partition = table.Column<int>(type: "integer", nullable: false),
                    Target = table.Column<string>(type: "character varying(191)", maxLength: 191, nullable: false, collation: "C"),
                    Kind = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Payload = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    Sender = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    Start = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    Due = table.Column<long>(type: "bigint", nullable: false),
                    Seen = table.Column<long>(type: "bigint", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    Trial = table.Column<long>(type: "bigint", nullable: false),
                    KeepUntil = table.Column<long>(type: "bigint", nullable: true),
                    Done = table.Column<bool>(type: "boolean", nullable: false),
                    ReplyTo = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    KeptBy = table.Column<short>(type: "smallint", nullable: true),
                    ReleasedBy = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_message", x => new { x.Id, x.InboxScope });
                    table.CheckConstraint("CK_elsa_engine_message_KeptBy", "\"KeptBy\" IS NULL OR (\"KeptBy\" IN (0, 1) AND \"Done\")");
                    table.CheckConstraint("CK_elsa_engine_message_ReleasedBy", "\"ReleasedBy\" IS NULL OR (\"ReleasedBy\" > 0 AND \"InboxScope\" IN (-4, -5))");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_node",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                    ReadableStoreSchema = table.Column<string>(type: "text", nullable: false, defaultValue: "", collation: "C"),
                    ReadableMessageProtocol = table.Column<string>(type: "text", nullable: false, defaultValue: "", collation: "C"),
                    ReadableJournalCodec = table.Column<string>(type: "text", nullable: false, defaultValue: "", collation: "C"),
                    SeenAt = table.Column<long>(type: "bigint", nullable: false),
                    LeaseUntil = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_node", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_operator_receipt",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Operation = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Reference = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Until = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_operator_receipt", x => new { x.Tenant, x.Operation });
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_park_skipped_event",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Key = table.Column<string>(type: "character varying(321)", maxLength: 321, nullable: false, collation: "C"),
                    Wait = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                    Event = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_park_skipped_event", x => new { x.Reference, x.Key, x.Wait, x.Event });
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_partition",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    Owner = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    Epoch = table.Column<long>(type: "bigint", nullable: false),
                    WindowStart = table.Column<long>(type: "bigint", nullable: true),
                    WindowEnd = table.Column<long>(type: "bigint", nullable: true),
                    Position = table.Column<long>(type: "bigint", nullable: false),
                    Died = table.Column<bool>(type: "boolean", nullable: false),
                    Backlog = table.Column<int>(type: "integer", nullable: false, defaultValue: 0)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_partition", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_playback_activity",
                columns: table => new
                {
                    Partition = table.Column<int>(type: "integer", nullable: false),
                    Actor = table.Column<string>(type: "character varying(191)", maxLength: 191, nullable: false, collation: "C"),
                    Activity = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Ordinal = table.Column<long>(type: "bigint", nullable: false),
                    Sequence = table.Column<long>(type: "bigint", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    CommitOrdinal = table.Column<int>(type: "integer", nullable: false),
                    Observation = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    RecordedAt = table.Column<long>(type: "bigint", nullable: false),
                    Parent = table.Column<string>(type: "text", nullable: true, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_playback_activity", x => new { x.Partition, x.Actor, x.Activity });
                    table.CheckConstraint("CK_elsa_engine_playback_activity_CommitOrdinal", "\"CommitOrdinal\" >= 0");
                    table.CheckConstraint("CK_elsa_engine_playback_activity_Ordinal", "\"Ordinal\" >= 0");
                    table.CheckConstraint("CK_elsa_engine_playback_activity_Revision", "\"Revision\" > 0");
                    table.CheckConstraint("CK_elsa_engine_playback_activity_Sequence", "\"Sequence\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_playback_gap",
                columns: table => new
                {
                    Partition = table.Column<int>(type: "integer", nullable: false),
                    Actor = table.Column<string>(type: "character varying(191)", maxLength: 191, nullable: false, collation: "C"),
                    Sequence = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_playback_gap", x => new { x.Partition, x.Actor, x.Sequence });
                    table.CheckConstraint("CK_elsa_engine_playback_gap_Sequence", "\"Sequence\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_playback_scope",
                columns: table => new
                {
                    Partition = table.Column<int>(type: "integer", nullable: false),
                    Actor = table.Column<string>(type: "character varying(191)", maxLength: 191, nullable: false, collation: "C"),
                    Scope = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Sequence = table.Column<long>(type: "bigint", nullable: false),
                    Ordinal = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_playback_scope", x => new { x.Partition, x.Actor, x.Scope, x.Sequence });
                    table.CheckConstraint("CK_elsa_engine_playback_scope_Ordinal", "\"Ordinal\" > 0");
                    table.CheckConstraint("CK_elsa_engine_playback_scope_Sequence", "\"Sequence\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_prepared_start",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Actor = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Partition = table.Column<int>(type: "integer", nullable: false),
                    Operation = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Fingerprint = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Executable = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    Deadline = table.Column<long>(type: "bigint", nullable: false),
                    FirstRevision = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_prepared_start", x => x.Reference);
                    table.CheckConstraint("CK_elsa_engine_prepared_start_Deadline", "\"Deadline\" > 0");
                    table.CheckConstraint("CK_elsa_engine_prepared_start_Fingerprint", "length(\"Fingerprint\") = 67");
                    table.CheckConstraint("CK_elsa_engine_prepared_start_FirstRevision", "\"FirstRevision\" > 0");
                    table.CheckConstraint("CK_elsa_engine_prepared_start_Operation", "length(\"Operation\") = 64");
                    table.CheckConstraint("CK_elsa_engine_prepared_start_Reference", "length(\"Reference\") = 64");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_prepared_wait_receipt",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Operation = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Request = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Cohort = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_prepared_wait_receipt", x => new { x.Tenant, x.Operation });
                    table.CheckConstraint("CK_elsa_engine_prepared_wait_receipt_Cohort", "length(\"Cohort\") = 64");
                    table.CheckConstraint("CK_elsa_engine_prepared_wait_receipt_Count", "\"Count\" BETWEEN 0 AND 10000");
                    table.CheckConstraint("CK_elsa_engine_prepared_wait_receipt_Operation", "length(\"Operation\") = 64");
                    table.CheckConstraint("CK_elsa_engine_prepared_wait_receipt_Request", "length(\"Request\") = 64");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_protected_timed_job",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false, collation: "C"),
                    InboxScope = table.Column<long>(type: "bigint", nullable: false),
                    Actor = table.Column<string>(type: "character varying(191)", maxLength: 191, nullable: false, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_protected_timed_job", x => new { x.Id, x.InboxScope });
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_public_event_host",
                columns: table => new
                {
                    Singleton = table.Column<bool>(type: "boolean", nullable: false),
                    ActorType = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    ProtectsStarts = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_public_event_host", x => x.Singleton);
                    table.CheckConstraint("CK_elsa_engine_public_event_host_Singleton", "\"Singleton\" = true");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_recorded_value",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Ordinal = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    Key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    ActivityExecution = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    RecordedAt = table.Column<long>(type: "bigint", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    Size = table.Column<int>(type: "integer", nullable: false),
                    ExpiresAt = table.Column<long>(type: "bigint", nullable: true),
                    Payload = table.Column<byte[]>(type: "bytea", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_recorded_value", x => new { x.Tenant, x.Reference, x.Revision, x.Ordinal });
                    table.CheckConstraint("CK_elsa_engine_recorded_value_Ordinal", "\"Ordinal\" > 0");
                    table.CheckConstraint("CK_elsa_engine_recorded_value_Revision", "\"Revision\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_recorded_value_read",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(36)", maxLength: 36, nullable: false, collation: "C"),
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Ordinal = table.Column<int>(type: "integer", nullable: false),
                    ReadAt = table.Column<long>(type: "bigint", nullable: false),
                    Subject = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Correlation = table.Column<string>(type: "text", nullable: false, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_recorded_value_read", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_reference_issuer",
                columns: table => new
                {
                    Singleton = table.Column<bool>(type: "boolean", nullable: false),
                    Key = table.Column<byte[]>(type: "bytea", nullable: false),
                    PartitionCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_reference_issuer", x => x.Singleton);
                    table.CheckConstraint("CK_elsa_engine_reference_issuer_PartitionCount", "\"PartitionCount\" > 0");
                    table.CheckConstraint("CK_elsa_engine_reference_issuer_Singleton", "\"Singleton\" = true");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_retention_policy",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    ActorType = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    FinishedTicks = table.Column<long>(type: "bigint", nullable: true),
                    CancelledTicks = table.Column<long>(type: "bigint", nullable: true),
                    FaultedTicks = table.Column<long>(type: "bigint", nullable: true),
                    Authentication = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_retention_policy", x => x.Tenant);
                    table.CheckConstraint("CK_elsa_engine_retention_policy_ActorType", "length(\"ActorType\") BETWEEN 1 AND 1538");
                    table.CheckConstraint("CK_elsa_engine_retention_policy_Authentication", "length(\"Authentication\") = 32");
                    table.CheckConstraint("CK_elsa_engine_retention_policy_CancelledTicks", "\"CancelledTicks\" >= 0");
                    table.CheckConstraint("CK_elsa_engine_retention_policy_FaultedTicks", "\"FaultedTicks\" >= 0");
                    table.CheckConstraint("CK_elsa_engine_retention_policy_FinishedTicks", "\"FinishedTicks\" >= 0");
                    table.CheckConstraint("CK_elsa_engine_retention_policy_Revision", "\"Revision\" > 0");
                    table.CheckConstraint("CK_elsa_engine_retention_policy_Tenant", "length(\"Tenant\") BETWEEN 1 AND 64 AND \"Tenant\" !~ '[^a-z0-9-]'");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_root",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Actor = table.Column<string>(type: "character varying(191)", maxLength: 191, nullable: false, collation: "C"),
                    Partition = table.Column<int>(type: "integer", nullable: false),
                    Creation = table.Column<long>(type: "bigint", nullable: false),
                    Creator = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    FirstRevision = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    Fingerprint = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Executable = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_root", x => x.Reference);
                    table.CheckConstraint("CK_elsa_engine_root_FirstRevision", "\"FirstRevision\" > 0");
                    table.CheckConstraint("CK_elsa_engine_root_Tenant", "length(\"Tenant\") BETWEEN 1 AND 64 AND \"Tenant\" !~ '[^a-z0-9-]'");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_root_response",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    ResponseKey = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    CapturedAt = table.Column<long>(type: "bigint", nullable: false),
                    Present = table.Column<bool>(type: "boolean", nullable: false),
                    Payload = table.Column<byte[]>(type: "bytea", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_root_response", x => x.Reference);
                    table.CheckConstraint("CK_elsa_engine_root_response_Payload", "octet_length(\"Payload\") <= 16728064 AND (\"Present\" OR \"Payload\" IS NULL)");
                    table.CheckConstraint("CK_elsa_engine_root_response_ResponseKey", "length(\"ResponseKey\") = 64");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_schedule",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Key = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                    Definition = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                    Reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    ActorType = table.Column<string>(type: "text", nullable: false, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_schedule", x => new { x.Tenant, x.Key });
                    table.UniqueConstraint("AK_elsa_engine_schedule_Reference", x => x.Reference);
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_schedule_control",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Key = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                    Definition = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    ActorType = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Fingerprint = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Reference = table.Column<string>(type: "text", nullable: true, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_schedule_control", x => new { x.Tenant, x.Key });
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_schedule_lineage",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    RootReference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Retired = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_schedule_lineage", x => x.Reference);
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_schedule_owner_mode",
                columns: table => new
                {
                    Singleton = table.Column<int>(type: "integer", nullable: false),
                    ScheduleActor = table.Column<string>(type: "text", nullable: true, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_schedule_owner_mode", x => x.Singleton);
                    table.CheckConstraint("CK_elsa_engine_schedule_owner_mode_Singleton", "\"Singleton\" = 1");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_start_receipt",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Operation = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Reference = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Until = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_start_receipt", x => new { x.Tenant, x.Operation });
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_store_version",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    StoreSchema = table.Column<int>(type: "integer", nullable: false),
                    MessageProtocol = table.Column<int>(type: "integer", nullable: false),
                    JournalCodec = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_store_version", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_subscription",
                columns: table => new
                {
                    Key = table.Column<string>(type: "character varying(321)", maxLength: 321, nullable: false, collation: "C"),
                    Actor = table.Column<string>(type: "character varying(191)", maxLength: 191, nullable: false, collation: "C"),
                    Wait = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                    Partition = table.Column<int>(type: "integer", nullable: false),
                    Start = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true, collation: "C"),
                    Registration = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    RetainFrom = table.Column<long>(type: "bigint", nullable: true),
                    CatchAfter = table.Column<long>(type: "bigint", nullable: true),
                    CatchThrough = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_subscription", x => new { x.Key, x.Actor, x.Wait });
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_worker_assignment",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Partition = table.Column<int>(type: "integer", nullable: false),
                    Actor = table.Column<string>(type: "character varying(191)", maxLength: 191, nullable: false, collation: "C"),
                    Creation = table.Column<long>(type: "bigint", nullable: false),
                    Generation = table.Column<long>(type: "bigint", nullable: false),
                    JobKey = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Deadline = table.Column<long>(type: "bigint", nullable: false),
                    OriginPartition = table.Column<int>(type: "integer", nullable: false),
                    OriginActor = table.Column<string>(type: "character varying(191)", maxLength: 191, nullable: false, collation: "C"),
                    OriginCreation = table.Column<long>(type: "bigint", nullable: false),
                    Slot = table.Column<int>(type: "integer", nullable: true),
                    Worker = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    Attempt = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    LeaseUntil = table.Column<long>(type: "bigint", nullable: true),
                    AttemptNumber = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    FailedAttempts = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    AvailableAt = table.Column<long>(type: "bigint", nullable: true),
                    Pool = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, defaultValue: "default", collation: "C"),
                    EnteredAt = table.Column<long>(type: "bigint", nullable: true),
                    ReceiptUntil = table.Column<long>(type: "bigint", nullable: true),
                    ReceiptResult = table.Column<byte[]>(type: "bytea", nullable: true),
                    PendingResult = table.Column<string>(type: "text", nullable: true, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_worker_assignment", x => new { x.Tenant, x.Partition, x.Actor, x.Creation, x.Generation });
                    table.CheckConstraint("CK_elsa_engine_worker_assignment_Assignment", "(\"ReceiptUntil\" IS NULL AND \"ReceiptResult\" IS NULL AND\n  ((\"Slot\" IS NULL AND \"Worker\" IS NULL AND \"Attempt\" IS NULL AND \"LeaseUntil\" IS NULL AND \"EnteredAt\" IS NULL) OR\n   (\"Slot\" IS NOT NULL AND \"Worker\" IS NOT NULL AND \"Attempt\" IS NOT NULL AND \"LeaseUntil\" IS NOT NULL AND \"AttemptNumber\" > 0))) OR\n(\"ReceiptUntil\" IS NOT NULL AND length(\"ReceiptResult\") = 32 AND \"ReceiptResult\" IS NOT NULL AND \"Slot\" IS NULL AND\n  \"Worker\" IS NOT NULL AND \"Attempt\" IS NOT NULL AND \"LeaseUntil\" IS NULL AND \"EnteredAt\" IS NOT NULL AND \"AttemptNumber\" > 0)");
                    table.CheckConstraint("CK_elsa_engine_worker_assignment_AvailableAt", "\"AvailableAt\" IS NULL OR (\"Slot\" IS NULL AND \"ReceiptUntil\" IS NULL)");
                    table.CheckConstraint("CK_elsa_engine_worker_assignment_Creation", "\"Creation\" > 0 AND \"OriginCreation\" > 0");
                    table.CheckConstraint("CK_elsa_engine_worker_assignment_Deadline", "\"Deadline\" > 0");
                    table.CheckConstraint("CK_elsa_engine_worker_assignment_Generation", "\"Generation\" >= 0 AND \"AttemptNumber\" >= 0 AND \"FailedAttempts\" >= 0");
                    table.CheckConstraint("CK_elsa_engine_worker_assignment_Pending", "\"PendingResult\" IS NULL OR (\"ReceiptUntil\" IS NULL AND \"Slot\" IS NOT NULL AND \"EnteredAt\" IS NOT NULL)");
                    table.CheckConstraint("CK_elsa_engine_worker_assignment_Slot", "\"Slot\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "elsa_engine_workflow_output",
                columns: table => new
                {
                    Tenant = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    CapturedAt = table.Column<long>(type: "bigint", nullable: false),
                    Names = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Output = table.Column<byte[]>(type: "bytea", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_engine_workflow_output", x => new { x.Tenant, x.Reference });
                    table.CheckConstraint("CK_elsa_engine_workflow_output_Names", "octet_length(\"Names\") <= 16752640");
                    table.CheckConstraint("CK_elsa_engine_workflow_output_Output", "octet_length(\"Output\") <= 16752640");
                    table.CheckConstraint("CK_elsa_engine_workflow_output_Revision", "\"Revision\" > 0");
                });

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
                column: "KeepUntil",
                filter: "\"KeepUntil\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_actor_Parent",
                table: "elsa_engine_actor",
                column: "Parent",
                filter: "\"Parent\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_actor_list_Correlation",
                table: "elsa_engine_actor_list",
                columns: new[] { "Tenant", "CorrelationKey", "SortAt", "Reference" },
                filter: "\"CorrelationKey\" IS NOT NULL");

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
                columns: new[] { "Tenant", "Key", "Operation" },
                unique: true,
                filter: "\"ReceiptUntil\" IS NOT NULL");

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
                columns: new[] { "Tenant", "Id" },
                filter: "\"Reference\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_event_start_target_Receipt",
                table: "elsa_engine_event_start_target",
                columns: new[] { "Tenant", "ReceiptUntil", "Id" },
                filter: "\"Reference\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_event_start_target_Reference",
                table: "elsa_engine_event_start_target",
                column: "Reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_event_start_target_Scan",
                table: "elsa_engine_event_start_target",
                columns: new[] { "Tenant", "Ordinal" },
                filter: "\"Reference\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_event_start_target_SlotPending",
                table: "elsa_engine_event_start_target",
                columns: new[] { "Tenant", "Slot", "Revision" },
                filter: "\"Reference\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_event_start_target_Tenant_Id",
                table: "elsa_engine_event_start_target",
                columns: new[] { "Tenant", "Id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_event_start_wait_CatchUp",
                table: "elsa_engine_event_start_wait",
                columns: new[] { "Tenant", "Key", "Wait" },
                filter: "\"CatchThrough\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_event_target_Pending",
                table: "elsa_engine_event_target",
                columns: new[] { "Tenant", "Publication", "Wait" },
                filter: "\"Reference\" IS NULL");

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
                columns: new[] { "Partition", "Seen", "Due", "Seq" },
                filter: "\"EventMatch\" IS NULL AND NOT \"Done\" AND \"InboxScope\" = -4 AND \"Id\" >= 'operator/' AND \"Id\" < 'operator0'")
                .Annotation("Npgsql:IndexInclude", new[] { "Target" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_message_Jobs",
                table: "elsa_engine_message",
                columns: new[] { "Partition", "Target", "JobGeneration" },
                filter: "\"InboxScope\" = -7");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_message_KeepUntil",
                table: "elsa_engine_message",
                column: "KeepUntil",
                filter: "\"Done\" AND \"KeptBy\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_message_Kept",
                table: "elsa_engine_message",
                columns: new[] { "Partition", "Target", "KeptBy", "Seq" },
                filter: "\"KeptBy\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_message_Partition_Due",
                table: "elsa_engine_message",
                columns: new[] { "Partition", "Due" },
                filter: "NOT \"Done\"");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_message_Partition_Seq",
                table: "elsa_engine_message",
                columns: new[] { "Partition", "Seq" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_message_Partition_Target_Seq",
                table: "elsa_engine_message",
                columns: new[] { "Partition", "Target", "Seq" },
                filter: "NOT \"Done\"");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_message_Pending",
                table: "elsa_engine_message",
                columns: new[] { "Partition", "Target", "Seq" },
                filter: "\"InboxScope\" = -4 AND \"Id\" >= 'operator/' AND \"Id\" < 'operator0' AND NOT \"Done\"")
                .Annotation("Npgsql:IndexInclude", new[] { "Due" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_message_Released",
                table: "elsa_engine_message",
                columns: new[] { "Partition", "Target", "ReleasedBy", "Seq" },
                filter: "\"ReleasedBy\" IS NOT NULL AND NOT \"Done\"");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_message_Self",
                table: "elsa_engine_message",
                columns: new[] { "Partition", "Target", "Id" },
                filter: "\"InboxScope\" = -5");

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
                columns: new[] { "Tenant", "ExpiresAt" },
                filter: "\"ExpiresAt\" IS NOT NULL");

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
                columns: new[] { "Tenant", "Executable" },
                filter: "\"Executable\" IS NOT NULL");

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
                columns: new[] { "Key", "Actor", "Wait" },
                filter: "\"CatchThrough\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_worker_assignment_OriginSlot",
                table: "elsa_engine_worker_assignment",
                columns: new[] { "Tenant", "OriginPartition", "OriginActor", "OriginCreation", "Slot" },
                unique: true,
                filter: "\"Slot\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_worker_assignment_PendingResult",
                table: "elsa_engine_worker_assignment",
                columns: new[] { "Partition", "Tenant", "Actor", "Creation", "Generation" },
                filter: "\"PendingResult\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_worker_assignment_Queued",
                table: "elsa_engine_worker_assignment",
                columns: new[] { "Tenant", "Pool", "Partition", "Actor", "Creation", "Generation" },
                filter: "\"Slot\" IS NULL AND \"ReceiptUntil\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_engine_worker_assignment_ReceiptDue",
                table: "elsa_engine_worker_assignment",
                columns: new[] { "Tenant", "ReceiptUntil" },
                filter: "\"ReceiptUntil\" IS NOT NULL");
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
