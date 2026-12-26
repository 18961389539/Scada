using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddBusinessSemanticsRecomputeAndApprovals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RuleSnapshotHash",
                table: "TraceabilityRecord",
                type: "TEXT",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ApprovalNote",
                table: "TraceabilityManualRecord",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovedBy",
                table: "TraceabilityManualRecord",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ApprovedTs",
                table: "TraceabilityManualRecord",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RequiresApproval",
                table: "TraceabilityManualRecord",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Status",
                table: "TraceabilityManualRecord",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "Approved");

            migrationBuilder.AddColumn<string>(
                name: "RuleSetHash",
                table: "SpcSample",
                type: "TEXT",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "RuleVersion",
                table: "SpcSample",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ApprovalNote",
                table: "ProductionCountCorrection",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovedBy",
                table: "ProductionCountCorrection",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ApprovedTs",
                table: "ProductionCountCorrection",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReasonCode",
                table: "ProductionCountCorrection",
                type: "TEXT",
                maxLength: 40,
                nullable: false,
                defaultValue: "Other");

            migrationBuilder.AddColumn<bool>(
                name: "RequiresApproval",
                table: "ProductionCountCorrection",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "RuleVersionId",
                table: "ProductionCountCorrection",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Status",
                table: "ProductionCountCorrection",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "Approved");

            migrationBuilder.AddColumn<long>(
                name: "UpdatedTs",
                table: "ProductionCountCorrection",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateTable(
                name: "BusinessRecomputeRun",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Domain = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Scope = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: true),
                    FromTs = table.Column<long>(type: "INTEGER", nullable: false),
                    ToTs = table.Column<long>(type: "INTEGER", nullable: false),
                    BaselineVersionId = table.Column<long>(type: "INTEGER", nullable: true),
                    BaselineVersion = table.Column<int>(type: "INTEGER", nullable: true),
                    CandidateVersionId = table.Column<long>(type: "INTEGER", nullable: true),
                    CandidateVersion = table.Column<int>(type: "INTEGER", nullable: true),
                    CalendarVersion = table.Column<long>(type: "INTEGER", nullable: false),
                    TimeZoneId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    InputDigest = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false, defaultValue: ""),
                    BeforeHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false, defaultValue: ""),
                    AfterHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false, defaultValue: ""),
                    BeforeJson = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "{}"),
                    AfterJson = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "{}"),
                    DiffJson = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "[]"),
                    Summary = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false, defaultValue: ""),
                    Status = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false, defaultValue: "completed"),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    DurationMs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BusinessRecomputeRun", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityManualRecord_Status",
                table: "TraceabilityManualRecord",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionCountCorrection_Status",
                table: "ProductionCountCorrection",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_BusinessRecomputeRun_Domain_CreatedTs",
                table: "BusinessRecomputeRun",
                columns: new[] { "Domain", "CreatedTs" });

            migrationBuilder.CreateIndex(
                name: "IX_BusinessRecomputeRun_Domain_Scope_FromTs",
                table: "BusinessRecomputeRun",
                columns: new[] { "Domain", "Scope", "FromTs" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BusinessRecomputeRun");

            migrationBuilder.DropIndex(
                name: "IX_TraceabilityManualRecord_Status",
                table: "TraceabilityManualRecord");

            migrationBuilder.DropIndex(
                name: "IX_ProductionCountCorrection_Status",
                table: "ProductionCountCorrection");

            migrationBuilder.DropColumn(
                name: "RuleSnapshotHash",
                table: "TraceabilityRecord");

            migrationBuilder.DropColumn(
                name: "ApprovalNote",
                table: "TraceabilityManualRecord");

            migrationBuilder.DropColumn(
                name: "ApprovedBy",
                table: "TraceabilityManualRecord");

            migrationBuilder.DropColumn(
                name: "ApprovedTs",
                table: "TraceabilityManualRecord");

            migrationBuilder.DropColumn(
                name: "RequiresApproval",
                table: "TraceabilityManualRecord");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "TraceabilityManualRecord");

            migrationBuilder.DropColumn(
                name: "RuleSetHash",
                table: "SpcSample");

            migrationBuilder.DropColumn(
                name: "RuleVersion",
                table: "SpcSample");

            migrationBuilder.DropColumn(
                name: "ApprovalNote",
                table: "ProductionCountCorrection");

            migrationBuilder.DropColumn(
                name: "ApprovedBy",
                table: "ProductionCountCorrection");

            migrationBuilder.DropColumn(
                name: "ApprovedTs",
                table: "ProductionCountCorrection");

            migrationBuilder.DropColumn(
                name: "ReasonCode",
                table: "ProductionCountCorrection");

            migrationBuilder.DropColumn(
                name: "RequiresApproval",
                table: "ProductionCountCorrection");

            migrationBuilder.DropColumn(
                name: "RuleVersionId",
                table: "ProductionCountCorrection");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "ProductionCountCorrection");

            migrationBuilder.DropColumn(
                name: "UpdatedTs",
                table: "ProductionCountCorrection");
        }
    }
}
