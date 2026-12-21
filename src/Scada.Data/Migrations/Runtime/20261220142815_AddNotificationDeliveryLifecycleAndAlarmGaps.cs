using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddNotificationDeliveryLifecycleAndAlarmGaps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AlarmMonitoringGaps",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    StartTs = table.Column<long>(type: "INTEGER", nullable: false),
                    EndTs = table.Column<long>(type: "INTEGER", nullable: true),
                    FromEdge = table.Column<long>(type: "INTEGER", nullable: false),
                    ToEdge = table.Column<long>(type: "INTEGER", nullable: false),
                    LostEdges = table.Column<long>(type: "INTEGER", nullable: false),
                    SubscriptionDropped = table.Column<long>(type: "INTEGER", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, defaultValue: ""),
                    AreaIds = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    Detail = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    EndNote = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlarmMonitoringGaps", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "KioskConfirmationRecords",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PlaylistId = table.Column<int>(type: "INTEGER", nullable: false),
                    PlaylistRevision = table.Column<long>(type: "INTEGER", nullable: false),
                    DutyId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    TerminalId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    UserName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Workstation = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    ScreenId = table.Column<int>(type: "INTEGER", nullable: true),
                    ScreenRevision = table.Column<int>(type: "INTEGER", nullable: true),
                    RequestId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    ConfirmedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KioskConfirmationRecords", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "KioskDutySessions",
                columns: table => new
                {
                    DutyId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    PlaylistId = table.Column<int>(type: "INTEGER", nullable: false),
                    TerminalId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    UserName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    SessionId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SiteName = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    ScreenId = table.Column<int>(type: "INTEGER", nullable: true),
                    ScreenRevision = table.Column<int>(type: "INTEGER", nullable: true),
                    LastValidDataTs = table.Column<long>(type: "INTEGER", nullable: true),
                    StartedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    LastSeenTs = table.Column<long>(type: "INTEGER", nullable: false),
                    ExpiresTs = table.Column<long>(type: "INTEGER", nullable: false),
                    RevokedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    RevokeReason = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KioskDutySessions", x => x.DutyId);
                });

            migrationBuilder.CreateTable(
                name: "KioskDwellRecords",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    EntryId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    PlaylistId = table.Column<int>(type: "INTEGER", nullable: false),
                    PlaylistRevision = table.Column<long>(type: "INTEGER", nullable: false),
                    DutyId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    TerminalId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    UserName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ScreenId = table.Column<int>(type: "INTEGER", nullable: false),
                    ScreenRevision = table.Column<int>(type: "INTEGER", nullable: true),
                    Trigger = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    StartedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    EndedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    DurationMs = table.Column<long>(type: "INTEGER", nullable: false),
                    EndReason = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    RecordedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KioskDwellRecords", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AlarmMonitoringGaps_StartTs",
                table: "AlarmMonitoringGaps",
                column: "StartTs");

            migrationBuilder.CreateIndex(
                name: "IX_AlarmMonitoringGaps_StartTs_EndTs",
                table: "AlarmMonitoringGaps",
                columns: new[] { "StartTs", "EndTs" });

            migrationBuilder.CreateIndex(
                name: "IX_KioskConfirmationRecords_PlaylistId_PlaylistRevision",
                table: "KioskConfirmationRecords",
                columns: new[] { "PlaylistId", "PlaylistRevision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_KioskConfirmationRecords_RequestId",
                table: "KioskConfirmationRecords",
                column: "RequestId");

            migrationBuilder.CreateIndex(
                name: "IX_KioskDutySessions_ExpiresTs",
                table: "KioskDutySessions",
                column: "ExpiresTs");

            migrationBuilder.CreateIndex(
                name: "IX_KioskDutySessions_PlaylistId",
                table: "KioskDutySessions",
                column: "PlaylistId");

            migrationBuilder.CreateIndex(
                name: "IX_KioskDutySessions_TerminalId_RevokedTs",
                table: "KioskDutySessions",
                columns: new[] { "TerminalId", "RevokedTs" });

            migrationBuilder.CreateIndex(
                name: "IX_KioskDwellRecords_EntryId",
                table: "KioskDwellRecords",
                column: "EntryId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_KioskDwellRecords_PlaylistId_StartedTs",
                table: "KioskDwellRecords",
                columns: new[] { "PlaylistId", "StartedTs" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AlarmMonitoringGaps");

            migrationBuilder.DropTable(
                name: "KioskConfirmationRecords");

            migrationBuilder.DropTable(
                name: "KioskDutySessions");

            migrationBuilder.DropTable(
                name: "KioskDwellRecords");
        }
    }
}
