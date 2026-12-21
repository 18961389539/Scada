using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddReportRevisionMetadataAndJobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "AggregationProgress",
                table: "ReportRuns",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<long>(
                name: "AggregationUpdatedTs",
                table: "ReportRuns",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "CalendarVersion",
                table: "ReportRuns",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "DataCutoffTs",
                table: "ReportRuns",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "GapDurationMs",
                table: "ReportRuns",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "RevisionDiffJson",
                table: "ReportRuns",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<long>(
                name: "RevisionOfRunId",
                table: "ReportRuns",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RevisionReason",
                table: "ReportRuns",
                type: "TEXT",
                maxLength: 500,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "ReportJobs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    TemplateId = table.Column<int>(type: "INTEGER", nullable: false),
                    TemplateName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false),
                    PeriodKey = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    FromTs = table.Column<long>(type: "INTEGER", nullable: false),
                    ToTs = table.Column<long>(type: "INTEGER", nullable: false),
                    AtTs = table.Column<long>(type: "INTEGER", nullable: true),
                    Trigger = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    RequestedById = table.Column<int>(type: "INTEGER", nullable: true),
                    RequestedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    RequestedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    Progress = table.Column<int>(type: "INTEGER", nullable: false),
                    Stage = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Attempts = table.Column<int>(type: "INTEGER", nullable: false),
                    Error = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    RunId = table.Column<long>(type: "INTEGER", nullable: true),
                    StartedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    CompletedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    CancelledTs = table.Column<long>(type: "INTEGER", nullable: true),
                    RevisionOfRunId = table.Column<long>(type: "INTEGER", nullable: true),
                    RevisionReason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportJobs", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReportRuns_RevisionOfRunId",
                table: "ReportRuns",
                column: "RevisionOfRunId");

            migrationBuilder.CreateIndex(
                name: "IX_ReportJobs_Status_RequestedTs",
                table: "ReportJobs",
                columns: new[] { "Status", "RequestedTs" });

            migrationBuilder.CreateIndex(
                name: "IX_ReportJobs_TemplateId_RequestedTs",
                table: "ReportJobs",
                columns: new[] { "TemplateId", "RequestedTs" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReportJobs");

            migrationBuilder.DropIndex(
                name: "IX_ReportRuns_RevisionOfRunId",
                table: "ReportRuns");

            migrationBuilder.DropColumn(
                name: "AggregationProgress",
                table: "ReportRuns");

            migrationBuilder.DropColumn(
                name: "AggregationUpdatedTs",
                table: "ReportRuns");

            migrationBuilder.DropColumn(
                name: "CalendarVersion",
                table: "ReportRuns");

            migrationBuilder.DropColumn(
                name: "DataCutoffTs",
                table: "ReportRuns");

            migrationBuilder.DropColumn(
                name: "GapDurationMs",
                table: "ReportRuns");

            migrationBuilder.DropColumn(
                name: "RevisionDiffJson",
                table: "ReportRuns");

            migrationBuilder.DropColumn(
                name: "RevisionOfRunId",
                table: "ReportRuns");

            migrationBuilder.DropColumn(
                name: "RevisionReason",
                table: "ReportRuns");
        }
    }
}
