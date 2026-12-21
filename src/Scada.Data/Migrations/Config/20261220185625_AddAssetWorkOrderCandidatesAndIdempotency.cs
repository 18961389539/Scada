using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddAssetWorkOrderCandidatesAndIdempotency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RequestNo",
                table: "SparePartMovement",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FaultCode",
                table: "MaintenanceWorkOrder",
                type: "TEXT",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "AlarmWorkOrderCandidate",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DeviceId = table.Column<int>(type: "INTEGER", nullable: true),
                    AssetId = table.Column<int>(type: "INTEGER", nullable: true),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false),
                    FaultCode = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false, defaultValue: ""),
                    Message = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, defaultValue: ""),
                    Priority = table.Column<int>(type: "INTEGER", nullable: false),
                    AlarmCount = table.Column<int>(type: "INTEGER", nullable: false),
                    AlarmEventIdsJson = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "[]"),
                    FirstAlarmTs = table.Column<long>(type: "INTEGER", nullable: false),
                    LastAlarmTs = table.Column<long>(type: "INTEGER", nullable: false),
                    MaxAlarmLevel = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    WorkOrderId = table.Column<int>(type: "INTEGER", nullable: true),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: "")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlarmWorkOrderCandidate", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SparePartMovement_RequestNo",
                table: "SparePartMovement",
                column: "RequestNo",
                unique: true,
                filter: "\"RequestNo\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_MaintenanceWorkOrder_AssetId_FaultCode_CompletedTs",
                table: "MaintenanceWorkOrder",
                columns: new[] { "AssetId", "FaultCode", "CompletedTs" });

            migrationBuilder.CreateIndex(
                name: "IX_AlarmWorkOrderCandidate_DeviceId_FaultCode_Status",
                table: "AlarmWorkOrderCandidate",
                columns: new[] { "DeviceId", "FaultCode", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_AlarmWorkOrderCandidate_Status",
                table: "AlarmWorkOrderCandidate",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_AlarmWorkOrderCandidate_WorkOrderId",
                table: "AlarmWorkOrderCandidate",
                column: "WorkOrderId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AlarmWorkOrderCandidate");

            migrationBuilder.DropIndex(
                name: "IX_SparePartMovement_RequestNo",
                table: "SparePartMovement");

            migrationBuilder.DropIndex(
                name: "IX_MaintenanceWorkOrder_AssetId_FaultCode_CompletedTs",
                table: "MaintenanceWorkOrder");

            migrationBuilder.DropColumn(
                name: "RequestNo",
                table: "SparePartMovement");

            migrationBuilder.DropColumn(
                name: "FaultCode",
                table: "MaintenanceWorkOrder");
        }
    }
}
