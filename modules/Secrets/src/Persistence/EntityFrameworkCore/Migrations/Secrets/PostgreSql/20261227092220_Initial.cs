using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Elsa.Secrets.Persistence.EntityFrameworkCore.Migrations.Secrets.PostgreSql
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "__ElsaDatabaseIdentity_ElsaSecrets",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    DatabaseIdentity = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK___ElsaDatabaseIdentity_ElsaSecrets", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "__ElsaSchemaFinalization_ElsaSecrets",
                columns: table => new
                {
                    Family = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false, collation: "C"),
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
                    table.PrimaryKey("PK___ElsaSchemaFinalization_ElsaSecrets", x => x.Family);
                });

            migrationBuilder.CreateTable(
                name: "elsa_secrets",
                columns: table => new
                {
                    TenantId = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                    NormalizedName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                    Tombstone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    NameSearchKey = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    DisplayNameSearchKey = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    TypeNameLookupKey = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    StoreNameLookupKey = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    ScopeLookupKey = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, collation: "C"),
                    HasNonExpiringActiveVersion = table.Column<bool>(type: "boolean", nullable: false),
                    MaxActiveVersionExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Payload = table.Column<string>(type: "jsonb", nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ConcurrencyToken = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_secrets", x => new { x.TenantId, x.NormalizedName, x.Tombstone });
                });

            migrationBuilder.CreateIndex(
                name: "IX___ElsaDatabaseIdentity_ElsaSecrets_SchemaVersion",
                table: "__ElsaDatabaseIdentity_ElsaSecrets",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX___ElsaSchemaFinalization_ElsaSecrets_SchemaVersion",
                table: "__ElsaSchemaFinalization_ElsaSecrets",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_secrets_SchemaVersion",
                table: "elsa_secrets",
                column: "SchemaVersion");

            migrationBuilder.CreateIndex(
                name: "IX_elsa_secrets_tenantId_status_normalizedName",
                table: "elsa_secrets",
                columns: new[] { "TenantId", "Status", "NormalizedName" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "__ElsaDatabaseIdentity_ElsaSecrets");

            migrationBuilder.DropTable(
                name: "__ElsaSchemaFinalization_ElsaSecrets");

            migrationBuilder.DropTable(
                name: "elsa_secrets");
        }
    }
}
