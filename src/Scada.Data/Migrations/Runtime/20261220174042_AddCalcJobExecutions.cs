using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddCalcJobExecutions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CalcJobExecutions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    JobId = table.Column<int>(type: "INTEGER", nullable: false),
                    PublicationId = table.Column<long>(type: "INTEGER", nullable: true),
                    ScriptRevision = table.Column<long>(type: "INTEGER", nullable: false),
                    LibraryVersions = table.Column<string>(type: "TEXT", nullable: false),
                    PolicyVersion = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    ExecutorVersion = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    TerminationReason = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    ElapsedMs = table.Column<double>(type: "REAL", nullable: false),
                    Success = table.Column<bool>(type: "INTEGER", nullable: false),
                    Error = table.Column<string>(type: "TEXT", nullable: true),
                    Ts = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CalcJobExecutions", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CalcJobExecutions_JobId_Id",
                table: "CalcJobExecutions",
                columns: new[] { "JobId", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CalcJobExecutions");
        }
    }
}
