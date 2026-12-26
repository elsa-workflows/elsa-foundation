using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Migrations.Runtime.MySql
{
    /// <inheritdoc />
    public partial class DeleteReleasedExecutablePins : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The runs that the old pins protect are in the engine tables that this version creates anew, so the pins go with them.
            migrationBuilder.DropTable(
                name: "elsa_runtime_executable_pin_scan");

            migrationBuilder.DropTable(
                name: "RuntimeExecutablePins");

            migrationBuilder.CreateTable(
                name: "RuntimeExecutablePins",
                columns: table => new
                {
                    Id = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    ScopeKey = table.Column<string>(type: "longtext", nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    Fingerprint = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    ArtifactId = table.Column<string>(type: "longtext", nullable: false),
                    ContentJson = table.Column<string>(type: "longtext", nullable: false),
                    SchemaVersion = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    InsertionOrdinal = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RuntimeExecutablePins", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_runtime_executable_pin_scan",
                columns: table => new
                {
                    ScopeKeyHash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    ScopeKey = table.Column<string>(type: "longtext", nullable: false),
                    SchemaVersion = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    LastOrdinal = table.Column<long>(type: "bigint", nullable: false),
                    Pass = table.Column<Guid>(type: "char(36)", nullable: false),
                    Through = table.Column<long>(type: "bigint", nullable: true),
                    AfterOrdinal = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_executable_pin_scan", x => x.ScopeKeyHash);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_ExecutablePin_Open",
                table: "RuntimeExecutablePins",
                columns: new[] { "ScopeKeyHash", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_RuntimeExecutablePins_SchemaVersion",
                table: "RuntimeExecutablePins",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_ExecutablePin_Scan",
                table: "RuntimeExecutablePins",
                columns: new[] { "ScopeKeyHash", "InsertionOrdinal" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_executable_pin_scan_SchemaVersion",
                table: "elsa_runtime_executable_pin_scan",
                column: "SchemaVersion");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "elsa_runtime_executable_pin_scan");

            migrationBuilder.DropTable(
                name: "RuntimeExecutablePins");

            migrationBuilder.CreateTable(
                name: "RuntimeExecutablePins",
                columns: table => new
                {
                    Id = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    ScopeKey = table.Column<string>(type: "longtext", nullable: false),
                    ScopeKeyHash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    Fingerprint = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    ArtifactId = table.Column<string>(type: "longtext", nullable: true),
                    ContentJson = table.Column<string>(type: "longtext", nullable: true),
                    SchemaVersion = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    ReleasedAtUtcTicks = table.Column<long>(type: "bigint", nullable: true),
                    InsertionOrdinal = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RuntimeExecutablePins", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_runtime_executable_pin_scan",
                columns: table => new
                {
                    ScopeKeyHash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    ScopeKey = table.Column<string>(type: "longtext", nullable: false),
                    SchemaVersion = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    LastOrdinal = table.Column<long>(type: "bigint", nullable: false),
                    Pass = table.Column<Guid>(type: "char(36)", nullable: false),
                    Through = table.Column<long>(type: "bigint", nullable: true),
                    AfterOrdinal = table.Column<long>(type: "bigint", nullable: false),
                    AfterId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_runtime_executable_pin_scan", x => x.ScopeKeyHash);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_ExecutablePin_Open",
                table: "RuntimeExecutablePins",
                columns: new[] { "ScopeKeyHash", "ReleasedAtUtcTicks", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_RuntimeExecutablePins_SchemaVersion",
                table: "RuntimeExecutablePins",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_ExecutablePin_Scan",
                table: "RuntimeExecutablePins",
                columns: new[] { "ScopeKeyHash", "ReleasedAtUtcTicks", "InsertionOrdinal", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_executable_pin_scan_SchemaVersion",
                table: "elsa_runtime_executable_pin_scan",
                column: "SchemaVersion");
        }
    }
}
