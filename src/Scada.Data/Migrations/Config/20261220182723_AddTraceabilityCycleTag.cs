using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddTraceabilityCycleTag : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CycleTagId",
                table: "TraceabilityJob",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityJob_CycleTagId",
                table: "TraceabilityJob",
                column: "CycleTagId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_TraceabilityJob_CycleTagId",
                table: "TraceabilityJob");

            migrationBuilder.DropColumn(
                name: "CycleTagId",
                table: "TraceabilityJob");
        }
    }
}
