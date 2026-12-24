using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddDeviceStateTransitions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DeviceStateTransitions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DeviceId = table.Column<int>(type: "INTEGER", nullable: false),
                    DeviceName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false, defaultValue: ""),
                    Source = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false, defaultValue: "collector"),
                    Trigger = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false, defaultValue: ""),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, defaultValue: ""),
                    PreviousState = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    CurrentState = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    OccurredTs = table.Column<long>(type: "INTEGER", nullable: false),
                    Error = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    RecoveryAction = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    Operator = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: "system")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeviceStateTransitions", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DeviceStateTransitions_DeviceId_OccurredTs",
                table: "DeviceStateTransitions",
                columns: new[] { "DeviceId", "OccurredTs" });

            migrationBuilder.CreateIndex(
                name: "IX_DeviceStateTransitions_OccurredTs",
                table: "DeviceStateTransitions",
                column: "OccurredTs");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DeviceStateTransitions");
        }
    }
}
