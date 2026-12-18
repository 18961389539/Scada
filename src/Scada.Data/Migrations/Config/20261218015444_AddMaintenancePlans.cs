using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddMaintenancePlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PlanId",
                table: "MaintenanceWorkOrder",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "MaintenancePlan",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AssetId = table.Column<int>(type: "INTEGER", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    IntervalDays = table.Column<int>(type: "INTEGER", nullable: false),
                    Owner = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    LastCompletedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    NextDueTs = table.Column<long>(type: "INTEGER", nullable: true),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: "")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MaintenancePlan", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MaintenancePlan_Asset_AssetId",
                        column: x => x.AssetId,
                        principalTable: "Asset",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MaintenanceWorkOrder_PlanId",
                table: "MaintenanceWorkOrder",
                column: "PlanId");

            migrationBuilder.CreateIndex(
                name: "IX_MaintenancePlan_AssetId",
                table: "MaintenancePlan",
                column: "AssetId");

            migrationBuilder.CreateIndex(
                name: "IX_MaintenancePlan_AssetId_NextDueTs",
                table: "MaintenancePlan",
                columns: new[] { "AssetId", "NextDueTs" });

            migrationBuilder.AddForeignKey(
                name: "FK_MaintenanceWorkOrder_MaintenancePlan_PlanId",
                table: "MaintenanceWorkOrder",
                column: "PlanId",
                principalTable: "MaintenancePlan",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_MaintenanceWorkOrder_MaintenancePlan_PlanId",
                table: "MaintenanceWorkOrder");

            migrationBuilder.DropTable(
                name: "MaintenancePlan");

            migrationBuilder.DropIndex(
                name: "IX_MaintenanceWorkOrder_PlanId",
                table: "MaintenanceWorkOrder");

            migrationBuilder.DropColumn(
                name: "PlanId",
                table: "MaintenanceWorkOrder");
        }
    }
}
