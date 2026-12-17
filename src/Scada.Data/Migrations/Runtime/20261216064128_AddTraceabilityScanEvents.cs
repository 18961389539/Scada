using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddTraceabilityScanEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TraceabilityScanEvent",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    JobId = table.Column<int>(type: "INTEGER", nullable: false),
                    JobName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false),
                    Sn = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    RunKind = table.Column<int>(type: "INTEGER", nullable: false),
                    Ts = table.Column<long>(type: "INTEGER", nullable: false),
                    Detail = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TraceabilityScanEvent", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityScanEvent_AreaId_Ts",
                table: "TraceabilityScanEvent",
                columns: new[] { "AreaId", "Ts" });

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityScanEvent_JobId_Ts",
                table: "TraceabilityScanEvent",
                columns: new[] { "JobId", "Ts" });

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityScanEvent_Sn_Ts",
                table: "TraceabilityScanEvent",
                columns: new[] { "Sn", "Ts" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TraceabilityScanEvent");
        }
    }
}
