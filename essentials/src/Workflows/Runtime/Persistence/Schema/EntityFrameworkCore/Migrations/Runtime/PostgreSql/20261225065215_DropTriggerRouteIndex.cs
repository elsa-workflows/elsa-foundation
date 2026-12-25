using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Migrations.Runtime.PostgreSql
{
    /// <inheritdoc />
    public partial class DropTriggerRouteIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_elsa_runtime_trigger_binding_route_convergence",
                table: "elsa_runtime_workflow_trigger_binding");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_elsa_runtime_trigger_binding_route_convergence",
                table: "elsa_runtime_workflow_trigger_binding",
                columns: new[] { "ScopeKeyHash", "StimulusTypeLookupKey", "IsActive" })
                .Annotation("Npgsql:IndexInclude", new[] { "StimulusLookupKey", "StimulusHash" });
        }
    }
}
