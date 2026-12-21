using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddShiftSettlements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ShiftSettlements",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    JobId = table.Column<int>(type: "INTEGER", nullable: false),
                    ShiftKey = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    ShiftStarts = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    FromTs = table.Column<long>(type: "INTEGER", nullable: false),
                    ToTs = table.Column<long>(type: "INTEGER", nullable: false),
                    TimeZoneId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    CalendarVersion = table.Column<long>(type: "INTEGER", nullable: false),
                    FormulaVersion = table.Column<long>(type: "INTEGER", nullable: false),
                    FormulaHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Formula = table.Column<string>(type: "TEXT", nullable: false),
                    ConfigJson = table.Column<string>(type: "TEXT", nullable: false),
                    ValuesJson = table.Column<string>(type: "TEXT", nullable: false),
                    SampleCount = table.Column<int>(type: "INTEGER", nullable: false),
                    AbnormalSamples = table.Column<int>(type: "INTEGER", nullable: false),
                    IncludesSimulation = table.Column<bool>(type: "INTEGER", nullable: false),
                    HoldSec = table.Column<double>(type: "REAL", nullable: false),
                    ZeroSec = table.Column<double>(type: "REAL", nullable: false),
                    SkipSec = table.Column<double>(type: "REAL", nullable: false),
                    InputDigest = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SettledAtTs = table.Column<long>(type: "INTEGER", nullable: false),
                    SettledBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShiftSettlements", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ShiftSettlements_JobId_ShiftKey_SettledAtTs",
                table: "ShiftSettlements",
                columns: new[] { "JobId", "ShiftKey", "SettledAtTs" });

            migrationBuilder.CreateIndex(
                name: "IX_ShiftSettlements_JobId_TimeZoneId_CalendarVersion_FormulaVersion",
                table: "ShiftSettlements",
                columns: new[] { "JobId", "TimeZoneId", "CalendarVersion", "FormulaVersion" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ShiftSettlements");
        }
    }
}
