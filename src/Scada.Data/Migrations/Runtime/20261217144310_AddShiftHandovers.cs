using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddShiftHandovers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ShiftHandover",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    ShiftName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: true),
                    AreaName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    HandoverBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    CutoffTs = table.Column<long>(type: "INTEGER", nullable: true),
                    SubmittedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    DraftJson = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "{}"),
                    SnapshotJson = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "{}"),
                    AcceptedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    AcceptedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    AcceptedVersion = table.Column<long>(type: "INTEGER", nullable: true),
                    AcceptNote = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShiftHandover", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ShiftHandoverFollowUp",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SourceType = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false, defaultValue: ""),
                    SourceId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false, defaultValue: ""),
                    Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false, defaultValue: ""),
                    LinkPath = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, defaultValue: ""),
                    Owner = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    NextCheck = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, defaultValue: ""),
                    ReviewDueTs = table.Column<long>(type: "INTEGER", nullable: true),
                    Status = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false, defaultValue: "Open"),
                    OriginHandoverId = table.Column<int>(type: "INTEGER", nullable: true),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    ClosedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    ClosedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    CloseNote = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShiftHandoverFollowUp", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ShiftHandover_CreatedBy_Status",
                table: "ShiftHandover",
                columns: new[] { "CreatedBy", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ShiftHandover_Status",
                table: "ShiftHandover",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_ShiftHandover_Status_SubmittedTs",
                table: "ShiftHandover",
                columns: new[] { "Status", "SubmittedTs" });

            migrationBuilder.CreateIndex(
                name: "IX_ShiftHandoverFollowUp_SourceType_SourceId",
                table: "ShiftHandoverFollowUp",
                columns: new[] { "SourceType", "SourceId" });

            migrationBuilder.CreateIndex(
                name: "IX_ShiftHandoverFollowUp_Status",
                table: "ShiftHandoverFollowUp",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ShiftHandover");

            migrationBuilder.DropTable(
                name: "ShiftHandoverFollowUp");
        }
    }
}
