using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Elsa.PacedCalls.Persistence.EntityFrameworkCore.Migrations.PacedCalls.SqlServer
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "__ElsaDatabaseIdentity_ElsaPacedCalls",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    DatabaseIdentity = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK___ElsaDatabaseIdentity_ElsaPacedCalls", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "__ElsaSchemaFinalization_ElsaPacedCalls",
                columns: table => new
                {
                    Family = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    DatabaseIdentity = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    FinalizedVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    IntentJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    HoldsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    HistoryJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    FinishJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    FinishHistoryJson = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK___ElsaSchemaFinalization_ElsaPacedCalls", x => x.Family);
                });

            migrationBuilder.CreateTable(
                name: "elsa_paced_calls",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    TenantId = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Endpoint = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    RunId = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    WaitId = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Request = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedAt = table.Column<long>(type: "bigint", nullable: false),
                    ExpiresAt = table.Column<long>(type: "bigint", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    DueAt = table.Column<long>(type: "bigint", nullable: false),
                    Attempt = table.Column<int>(type: "int", nullable: false),
                    FailedAttempts = table.Column<int>(type: "int", nullable: false),
                    IsTest = table.Column<bool>(type: "bit", nullable: false),
                    SlotUntil = table.Column<long>(type: "bigint", nullable: true),
                    MayHaveArrived = table.Column<bool>(type: "bit", nullable: false),
                    Outcome = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: true),
                    Response = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Reason = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_paced_calls", x => new { x.TenantId, x.Id });
                });

            migrationBuilder.CreateTable(
                name: "elsa_paced_endpoints",
                columns: table => new
                {
                    Endpoint = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    TenantId = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false, collation: "Latin1_General_100_BIN2"),
                    ParallelCalls = table.Column<int>(type: "int", nullable: false),
                    NextStartAt = table.Column<long>(type: "bigint", nullable: false),
                    FailuresInARow = table.Column<int>(type: "int", nullable: false),
                    ClosedAt = table.Column<long>(type: "bigint", nullable: true),
                    FailedTests = table.Column<int>(type: "int", nullable: false),
                    PausedAt = table.Column<long>(type: "bigint", nullable: true),
                    SchemaVersion = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_paced_endpoints", x => new { x.TenantId, x.Endpoint });
                });

            migrationBuilder.CreateIndex(
                name: "IX___ElsaDatabaseIdentity_ElsaPacedCalls_SchemaVersion",
                table: "__ElsaDatabaseIdentity_ElsaPacedCalls",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX___ElsaSchemaFinalization_ElsaPacedCalls_SchemaVersion",
                table: "__ElsaSchemaFinalization_ElsaPacedCalls",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_paced_calls_SchemaVersion",
                table: "elsa_paced_calls",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_paced_calls_TenantId_Status_Endpoint_DueAt_Id_CreatedAt",
                table: "elsa_paced_calls",
                columns: new[] { "TenantId", "Status", "Endpoint", "DueAt", "Id", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_paced_calls_TenantId_Status_ExpiresAt",
                table: "elsa_paced_calls",
                columns: new[] { "TenantId", "Status", "ExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_paced_endpoints_SchemaVersion",
                table: "elsa_paced_endpoints",
                column: "SchemaVersion");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "__ElsaDatabaseIdentity_ElsaPacedCalls");

            migrationBuilder.DropTable(
                name: "__ElsaSchemaFinalization_ElsaPacedCalls");

            migrationBuilder.DropTable(
                name: "elsa_paced_calls");

            migrationBuilder.DropTable(
                name: "elsa_paced_endpoints");
        }
    }
}
