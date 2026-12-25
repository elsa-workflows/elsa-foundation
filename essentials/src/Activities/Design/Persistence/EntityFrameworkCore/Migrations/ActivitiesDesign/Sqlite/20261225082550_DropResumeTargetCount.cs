using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Elsa.Activities.Design.Persistence.EntityFrameworkCore.Migrations.ActivitiesDesign.Sqlite
{
    /// <inheritdoc />
    public partial class DropResumeTargetCount : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ResumeTargetCount",
                table: "elsa_activity_version_publications");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ResumeTargetCount",
                table: "elsa_activity_version_publications",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);
        }
    }
}
