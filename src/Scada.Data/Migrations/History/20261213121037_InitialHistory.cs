using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.History
{
    /// <inheritdoc />
    public partial class InitialHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Agg5Min",
                columns: table => new
                {
                    TagId = table.Column<int>(type: "INTEGER", nullable: false),
                    Ts = table.Column<long>(type: "INTEGER", nullable: false),
                    Avg = table.Column<double>(type: "REAL", nullable: false),
                    Min = table.Column<double>(type: "REAL", nullable: false),
                    Max = table.Column<double>(type: "REAL", nullable: false),
                    Count = table.Column<int>(type: "INTEGER", nullable: false),
                    BadCount = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    SimulatedCount = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Agg5Min", x => new { x.TagId, x.Ts });
                });

            migrationBuilder.CreateTable(
                name: "AggHour",
                columns: table => new
                {
                    TagId = table.Column<int>(type: "INTEGER", nullable: false),
                    Ts = table.Column<long>(type: "INTEGER", nullable: false),
                    Avg = table.Column<double>(type: "REAL", nullable: false),
                    Min = table.Column<double>(type: "REAL", nullable: false),
                    Max = table.Column<double>(type: "REAL", nullable: false),
                    Count = table.Column<int>(type: "INTEGER", nullable: false),
                    BadCount = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    SimulatedCount = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AggHour", x => new { x.TagId, x.Ts });
                });

            migrationBuilder.CreateTable(
                name: "HistoryValue",
                columns: table => new
                {
                    TagId = table.Column<int>(type: "INTEGER", nullable: false),
                    Ts = table.Column<long>(type: "INTEGER", nullable: false),
                    Value = table.Column<double>(type: "REAL", nullable: false),
                    Quality = table.Column<int>(type: "INTEGER", nullable: false),
                    Text = table.Column<string>(type: "TEXT", nullable: true),
                    Simulated = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HistoryValue", x => new { x.TagId, x.Ts });
                });

            migrationBuilder.CreateTable(
                name: "PendingAggregation",
                columns: table => new
                {
                    WindowMs = table.Column<int>(type: "INTEGER", nullable: false),
                    Ts = table.Column<long>(type: "INTEGER", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PendingAggregation", x => new { x.WindowMs, x.Ts });
                });

            migrationBuilder.CreateIndex(
                name: "IX_Agg5Min_Ts",
                table: "Agg5Min",
                column: "Ts");

            migrationBuilder.CreateIndex(
                name: "IX_AggHour_Ts",
                table: "AggHour",
                column: "Ts");

            migrationBuilder.CreateIndex(
                name: "IX_HistoryValue_Ts",
                table: "HistoryValue",
                column: "Ts");

            migrationBuilder.Sql("""
                CREATE TRIGGER HistoryValue_QueueAggregation AFTER INSERT ON HistoryValue
                BEGIN
                    INSERT INTO PendingAggregation (WindowMs, Ts, Revision)
                    VALUES (300000, NEW.Ts - ((NEW.Ts % 300000 + 300000) % 300000), 1)
                    ON CONFLICT(WindowMs, Ts) DO UPDATE SET Revision = Revision + 1;
                END;
                """);

            migrationBuilder.Sql("""
                CREATE TRIGGER Agg5Min_QueueAggregation AFTER INSERT ON Agg5Min
                BEGIN
                    INSERT INTO PendingAggregation (WindowMs, Ts, Revision)
                    VALUES (3600000, NEW.Ts - ((NEW.Ts % 3600000 + 3600000) % 3600000), 1)
                    ON CONFLICT(WindowMs, Ts) DO UPDATE SET Revision = Revision + 1;
                END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Agg5Min");

            migrationBuilder.DropTable(
                name: "AggHour");

            migrationBuilder.DropTable(
                name: "HistoryValue");

            migrationBuilder.DropTable(
                name: "PendingAggregation");
        }
    }
}
