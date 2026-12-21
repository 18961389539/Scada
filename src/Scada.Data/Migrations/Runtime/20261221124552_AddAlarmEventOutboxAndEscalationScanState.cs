using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddAlarmEventOutboxAndEscalationScanState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SourceEventId",
                table: "NotificationOutbox",
                type: "TEXT",
                maxLength: 80,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AlarmEventOutbox",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    EventId = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    AlarmEventId = table.Column<int>(type: "INTEGER", nullable: false),
                    Action = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Attempts = table.Column<int>(type: "INTEGER", nullable: false),
                    NextAttemptTs = table.Column<long>(type: "INTEGER", nullable: false),
                    LeaseUntilTs = table.Column<long>(type: "INTEGER", nullable: true),
                    ProcessedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    LastError = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    EventVersion = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlarmEventOutbox", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AlarmEventOutbox_AlarmEvent_AlarmEventId",
                        column: x => x.AlarmEventId,
                        principalTable: "AlarmEvent",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "EscalationScanStates",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    LastStartTs = table.Column<long>(type: "INTEGER", nullable: true),
                    LastAlarmId = table.Column<int>(type: "INTEGER", nullable: true),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    PriorityLastStartTs = table.Column<long>(type: "INTEGER", nullable: true),
                    PriorityLastAlarmId = table.Column<int>(type: "INTEGER", nullable: true),
                    PriorityUpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    LastRoundScanned = table.Column<int>(type: "INTEGER", nullable: false),
                    LastRoundPriorityScanned = table.Column<int>(type: "INTEGER", nullable: false),
                    LastRoundElapsedMs = table.Column<long>(type: "INTEGER", nullable: false),
                    LastRoundLongestUnscannedMs = table.Column<long>(type: "INTEGER", nullable: false),
                    LastRoundCompletedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EscalationScanStates", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_NotificationOutbox_SourceEventId",
                table: "NotificationOutbox",
                column: "SourceEventId");

            migrationBuilder.CreateIndex(
                name: "IX_AlarmEventOutbox_AlarmEventId_EventVersion",
                table: "AlarmEventOutbox",
                columns: new[] { "AlarmEventId", "EventVersion" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AlarmEventOutbox_EventId",
                table: "AlarmEventOutbox",
                column: "EventId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AlarmEventOutbox_Status_LeaseUntilTs",
                table: "AlarmEventOutbox",
                columns: new[] { "Status", "LeaseUntilTs" });

            migrationBuilder.CreateIndex(
                name: "IX_AlarmEventOutbox_Status_NextAttemptTs",
                table: "AlarmEventOutbox",
                columns: new[] { "Status", "NextAttemptTs" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AlarmEventOutbox");

            migrationBuilder.DropTable(
                name: "EscalationScanStates");

            migrationBuilder.DropIndex(
                name: "IX_NotificationOutbox_SourceEventId",
                table: "NotificationOutbox");

            migrationBuilder.DropColumn(
                name: "SourceEventId",
                table: "NotificationOutbox");
        }
    }
}
