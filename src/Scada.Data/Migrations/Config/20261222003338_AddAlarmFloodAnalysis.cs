using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddAlarmFloodAnalysis : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DeviceDependency",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    UpstreamDeviceId = table.Column<int>(type: "INTEGER", nullable: false),
                    DownstreamDeviceId = table.Column<int>(type: "INTEGER", nullable: false),
                    Relation = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeviceDependency", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MaintenanceKnowledge",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    DeviceId = table.Column<int>(type: "INTEGER", nullable: true),
                    RuleId = table.Column<int>(type: "INTEGER", nullable: true),
                    Keywords = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Cause = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    Action = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    Reference = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MaintenanceKnowledge", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DeviceDependency_UpstreamDeviceId_DownstreamDeviceId",
                table: "DeviceDependency",
                columns: new[] { "UpstreamDeviceId", "DownstreamDeviceId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MaintenanceKnowledge_DeviceId",
                table: "MaintenanceKnowledge",
                column: "DeviceId");

            migrationBuilder.CreateIndex(
                name: "IX_MaintenanceKnowledge_Enabled",
                table: "MaintenanceKnowledge",
                column: "Enabled");

            migrationBuilder.CreateIndex(
                name: "IX_MaintenanceKnowledge_RuleId",
                table: "MaintenanceKnowledge",
                column: "RuleId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DeviceDependency");

            migrationBuilder.DropTable(
                name: "MaintenanceKnowledge");
        }
    }
}
