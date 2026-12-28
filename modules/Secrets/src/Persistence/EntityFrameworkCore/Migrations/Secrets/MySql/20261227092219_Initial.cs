using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Elsa.Secrets.Persistence.EntityFrameworkCore.Migrations.Secrets.MySql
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
                name: "__ElsaDatabaseIdentity_ElsaSecrets",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    DatabaseIdentity = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    SchemaVersion = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK___ElsaDatabaseIdentity_ElsaSecrets", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "__ElsaSchemaFinalization_ElsaSecrets",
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
                    table.PrimaryKey("PK___ElsaSchemaFinalization_ElsaSecrets", x => x.Family);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "elsa_secrets",
                columns: table => new
                {
                    TenantId = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_0900_bin"),
                    NormalizedName = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false, collation: "utf8mb4_0900_bin"),
                    Tombstone = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    NameSearchKey = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    DisplayNameSearchKey = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    TypeNameLookupKey = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    StoreNameLookupKey = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin"),
                    ScopeLookupKey = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin"),
                    Status = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "utf8mb4_0900_bin"),
                    HasNonExpiringActiveVersion = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    MaxActiveVersionExpiresAt = table.Column<long>(type: "bigint", nullable: true),
                    Payload = table.Column<string>(type: "json", nullable: false),
                    SchemaVersion = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    ConcurrencyToken = table.Column<byte[]>(type: "varbinary(16)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elsa_secrets", x => new { x.TenantId, x.NormalizedName, x.Tombstone });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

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
