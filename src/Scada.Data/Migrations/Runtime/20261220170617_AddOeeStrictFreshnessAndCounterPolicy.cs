using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddOeeStrictFreshnessAndCounterPolicy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "UnknownMs",
                table: "OeeRollup",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "RawCode",
                table: "DowntimeEvent",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "OeeCounterEvent",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    LineId = table.Column<int>(type: "INTEGER", nullable: false),
                    Ts = table.Column<long>(type: "INTEGER", nullable: false),
                    Counter = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    PrevValue = table.Column<double>(type: "REAL", nullable: false),
                    CurValue = table.Column<double>(type: "REAL", nullable: false),
                    Delta = table.Column<double>(type: "REAL", nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OeeCounterEvent", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "OeeCounterReset",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    LineId = table.Column<int>(type: "INTEGER", nullable: false),
                    DeclaredTs = table.Column<long>(type: "INTEGER", nullable: false),
                    DeclaredBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    ConsumedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    PrevValue = table.Column<double>(type: "REAL", nullable: true),
                    NewValue = table.Column<double>(type: "REAL", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OeeCounterReset", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "OeeExcludedInterval",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    LineId = table.Column<int>(type: "INTEGER", nullable: false),
                    StartTs = table.Column<long>(type: "INTEGER", nullable: false),
                    EndTs = table.Column<long>(type: "INTEGER", nullable: true),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    RawCode = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OeeExcludedInterval", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OeeCounterEvent_LineId_Ts",
                table: "OeeCounterEvent",
                columns: new[] { "LineId", "Ts" });

            migrationBuilder.CreateIndex(
                name: "IX_OeeCounterReset_LineId_ConsumedTs",
                table: "OeeCounterReset",
                columns: new[] { "LineId", "ConsumedTs" });

            migrationBuilder.CreateIndex(
                name: "IX_OeeExcludedInterval_LineId_EndTs",
                table: "OeeExcludedInterval",
                columns: new[] { "LineId", "EndTs" });

            migrationBuilder.CreateIndex(
                name: "IX_OeeExcludedInterval_LineId_StartTs",
                table: "OeeExcludedInterval",
                columns: new[] { "LineId", "StartTs" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OeeCounterEvent");

            migrationBuilder.DropTable(
                name: "OeeCounterReset");

            migrationBuilder.DropTable(
                name: "OeeExcludedInterval");

            migrationBuilder.DropColumn(
                name: "UnknownMs",
                table: "OeeRollup");

            migrationBuilder.DropColumn(
                name: "RawCode",
                table: "DowntimeEvent");
        }
    }
}
