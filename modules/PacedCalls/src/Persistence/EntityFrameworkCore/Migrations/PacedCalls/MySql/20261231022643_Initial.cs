using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Elsa.PacedCalls.Persistence.EntityFrameworkCore.Migrations.PacedCalls.MySql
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
                name: "__ElsaDatabaseIdentity_ElsaPacedCalls",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    DatabaseIdentity = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    SchemaVersion = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK___ElsaDatabaseIdentity_ElsaPacedCalls", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "__ElsaSchemaFinalization_ElsaPacedCalls",
                columns: table => new
                {
                    Family = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_0900_bin"),
                    SchemaVersion = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    DatabaseIdentity = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    FinalizedVersion = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    IntentJson = table.Column<string>(type: "longtext", nullable: true),
                    HoldsJson = table.Column<string>(type: "longtext", nullable: false),
                    HistoryJson = table.Column<string>(type: "longtext", nullable: false),
                    FinishJson = table.Column<string>(type: "longtext", nullable: true),
                    FinishHistoryJson = table.Column<string>(type: "longtext", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK___ElsaSchemaFinalization_ElsaPacedCalls", x => x.Family);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_paced_calls",
                columns: table => new
                {
                    Id = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_0900_bin"),
                    TenantId = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_0900_bin"),
                    Endpoint = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_0900_bin"),
                    RunId = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false),
                    WaitId = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false),
                    Request = table.Column<string>(type: "longtext", nullable: false),
                    CreatedAt = table.Column<long>(type: "bigint", nullable: false),
                    ExpiresAt = table.Column<long>(type: "bigint", nullable: false),
                    Status = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    DueAt = table.Column<long>(type: "bigint", nullable: false),
                    Attempt = table.Column<int>(type: "int", nullable: false),
                    FailedAttempts = table.Column<int>(type: "int", nullable: false),
                    IsTest = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    SlotUntil = table.Column<long>(type: "bigint", nullable: true),
                    MayHaveArrived = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Outcome = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: true),
                    Response = table.Column<string>(type: "longtext", nullable: true),
                    Reason = table.Column<string>(type: "longtext", nullable: true),
                    SchemaVersion = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_paced_calls", x => new { x.TenantId, x.Id });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_paced_endpoints",
                columns: table => new
                {
                    Endpoint = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_0900_bin"),
                    TenantId = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_0900_bin"),
                    ParallelCalls = table.Column<int>(type: "int", nullable: false),
                    NextStartAt = table.Column<long>(type: "bigint", nullable: false),
                    FailuresInARow = table.Column<int>(type: "int", nullable: false),
                    ClosedAt = table.Column<long>(type: "bigint", nullable: true),
                    FailedTests = table.Column<int>(type: "int", nullable: false),
                    PausedAt = table.Column<long>(type: "bigint", nullable: true),
                    SchemaVersion = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_paced_endpoints", x => new { x.TenantId, x.Endpoint });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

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
