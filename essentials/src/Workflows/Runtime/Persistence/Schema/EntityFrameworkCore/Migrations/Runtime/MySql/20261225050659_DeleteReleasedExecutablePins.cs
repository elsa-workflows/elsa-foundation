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
                name: "elsa_runtime_kernel_executable_pin_scan");

            migrationBuilder.DropTable(
                name: "RuntimeKernelExecutablePins");

            migrationBuilder.CreateTable(
                name: "RuntimeKernelExecutablePins",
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
                    table.PrimaryKey("PK_RuntimeKernelExecutablePins", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_runtime_kernel_executable_pin_scan",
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
                    table.PrimaryKey("PK_elsa_runtime_kernel_executable_pin_scan", x => x.ScopeKeyHash);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_KernelExecutablePin_Open",
                table: "RuntimeKernelExecutablePins",
                columns: new[] { "ScopeKeyHash", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_RuntimeKernelExecutablePins_SchemaVersion",
                table: "RuntimeKernelExecutablePins",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_KernelExecutablePin_Scan",
                table: "RuntimeKernelExecutablePins",
                columns: new[] { "ScopeKeyHash", "InsertionOrdinal" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_kernel_executable_pin_scan_SchemaVersion",
                table: "elsa_runtime_kernel_executable_pin_scan",
                column: "SchemaVersion");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "elsa_runtime_kernel_executable_pin_scan");

            migrationBuilder.DropTable(
                name: "RuntimeKernelExecutablePins");

            migrationBuilder.CreateTable(
                name: "RuntimeKernelExecutablePins",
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
                    table.PrimaryKey("PK_RuntimeKernelExecutablePins", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_runtime_kernel_executable_pin_scan",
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
                    table.PrimaryKey("PK_elsa_runtime_kernel_executable_pin_scan", x => x.ScopeKeyHash);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_KernelExecutablePin_Open",
                table: "RuntimeKernelExecutablePins",
                columns: new[] { "ScopeKeyHash", "ReleasedAtUtcTicks", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_RuntimeKernelExecutablePins_SchemaVersion",
                table: "RuntimeKernelExecutablePins",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_KernelExecutablePin_Scan",
                table: "RuntimeKernelExecutablePins",
                columns: new[] { "ScopeKeyHash", "ReleasedAtUtcTicks", "InsertionOrdinal", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_kernel_executable_pin_scan_SchemaVersion",
                table: "elsa_runtime_kernel_executable_pin_scan",
                column: "SchemaVersion");
        }
    }
}
