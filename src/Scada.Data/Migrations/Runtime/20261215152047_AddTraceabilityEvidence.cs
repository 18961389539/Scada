using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddTraceabilityEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "JobRevision",
                table: "TraceabilityRecord",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "OriginalRecordId",
                table: "TraceabilityRecord",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RunKind",
                table: "TraceabilityRecord",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "SampledTs",
                table: "TraceabilityRecord",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SnSource",
                table: "TraceabilityRecord",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "OriginalRecordId",
                table: "TraceabilityPendingScan",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RunKind",
                table: "TraceabilityPendingScan",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "AreaId",
                table: "TraceabilityAttempt",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "DeviceId",
                table: "TraceabilityAttempt",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "DuplicateOfRecordId",
                table: "TraceabilityAttempt",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FailureKind",
                table: "TraceabilityAttempt",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "JobName",
                table: "TraceabilityAttempt",
                type: "TEXT",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Sn",
                table: "TraceabilityAttempt",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "WindowDays",
                table: "TraceabilityAttempt",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "TraceabilityManualRecord",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    OriginalRecordId = table.Column<long>(type: "INTEGER", nullable: true),
                    AttemptId = table.Column<Guid>(type: "TEXT", nullable: true),
                    JobId = table.Column<int>(type: "INTEGER", nullable: false),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false),
                    JobName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    Sn = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Ts = table.Column<long>(type: "INTEGER", nullable: false),
                    ValuesJson = table.Column<string>(type: "TEXT", nullable: false),
                    Outcome = table.Column<int>(type: "INTEGER", nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false, defaultValue: "Manual"),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    OperatorUserId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    Operator = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TraceabilityManualRecord", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityRecord_JobId_Sn_Simulated_Ts",
                table: "TraceabilityRecord",
                columns: new[] { "JobId", "Sn", "Simulated", "Ts" });

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityRecord_JobRevision",
                table: "TraceabilityRecord",
                column: "JobRevision");

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityRecord_OriginalRecordId",
                table: "TraceabilityRecord",
                column: "OriginalRecordId");

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityRecord_RunKind",
                table: "TraceabilityRecord",
                column: "RunKind");

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityAttempt_AreaId_StartedTs",
                table: "TraceabilityAttempt",
                columns: new[] { "AreaId", "StartedTs" });

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityAttempt_DeviceId",
                table: "TraceabilityAttempt",
                column: "DeviceId");

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityAttempt_DuplicateOfRecordId",
                table: "TraceabilityAttempt",
                column: "DuplicateOfRecordId");

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityAttempt_FailureKind_StartedTs",
                table: "TraceabilityAttempt",
                columns: new[] { "FailureKind", "StartedTs" });

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityAttempt_JobId_StartedTs",
                table: "TraceabilityAttempt",
                columns: new[] { "JobId", "StartedTs" });

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityAttempt_Sn_StartedTs",
                table: "TraceabilityAttempt",
                columns: new[] { "Sn", "StartedTs" });

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityManualRecord_AreaId_Ts",
                table: "TraceabilityManualRecord",
                columns: new[] { "AreaId", "Ts" });

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityManualRecord_AttemptId",
                table: "TraceabilityManualRecord",
                column: "AttemptId");

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityManualRecord_JobId_Ts",
                table: "TraceabilityManualRecord",
                columns: new[] { "JobId", "Ts" });

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityManualRecord_OriginalRecordId",
                table: "TraceabilityManualRecord",
                column: "OriginalRecordId");

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityManualRecord_Sn_Ts",
                table: "TraceabilityManualRecord",
                columns: new[] { "Sn", "Ts" });

            migrationBuilder.Sql("""
                UPDATE "TraceabilityAttempt" SET "FailureKind" = CASE
                    WHEN "Error" LIKE '%重码%' THEN 2
                    WHEN "Error" LIKE '%SN 长度%' OR "Error" LIKE '%未绑定有效 SN%' THEN 1
                    WHEN "Error" LIKE '%采集点%' OR "Error" LIKE '%触发点%' OR "Error" LIKE '%SN 寄存器%' THEN 3
                    WHEN "Error" LIKE '%提交前中断%' THEN 6
                    WHEN "Error" LIKE '%采集或数据库提交失败%' THEN 5
                    ELSE 99 END
                WHERE "Reply" = 3 AND "Error" IS NOT NULL AND "FailureKind" = 0;
                """);
            migrationBuilder.Sql("""
                UPDATE "TraceabilityAttempt" SET "JobName" = COALESCE(
                    (SELECT "JobName" FROM "TraceabilityRecord" WHERE "JobId" = "TraceabilityAttempt"."JobId"
                     ORDER BY "Id" DESC LIMIT 1), '')
                WHERE "JobName" = '';
                """);
            migrationBuilder.Sql("""
                UPDATE "TraceabilityAttempt" SET "AreaId" = COALESCE(
                    (SELECT "AreaId" FROM "TraceabilityRecord" WHERE "JobId" = "TraceabilityAttempt"."JobId"
                     ORDER BY "Id" DESC LIMIT 1), 0)
                WHERE "AreaId" = 0;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TraceabilityManualRecord");

            migrationBuilder.DropIndex(
                name: "IX_TraceabilityRecord_JobId_Sn_Simulated_Ts",
                table: "TraceabilityRecord");

            migrationBuilder.DropIndex(
                name: "IX_TraceabilityRecord_JobRevision",
                table: "TraceabilityRecord");

            migrationBuilder.DropIndex(
                name: "IX_TraceabilityRecord_OriginalRecordId",
                table: "TraceabilityRecord");

            migrationBuilder.DropIndex(
                name: "IX_TraceabilityRecord_RunKind",
                table: "TraceabilityRecord");

            migrationBuilder.DropIndex(
                name: "IX_TraceabilityAttempt_AreaId_StartedTs",
                table: "TraceabilityAttempt");

            migrationBuilder.DropIndex(
                name: "IX_TraceabilityAttempt_DeviceId",
                table: "TraceabilityAttempt");

            migrationBuilder.DropIndex(
                name: "IX_TraceabilityAttempt_DuplicateOfRecordId",
                table: "TraceabilityAttempt");

            migrationBuilder.DropIndex(
                name: "IX_TraceabilityAttempt_FailureKind_StartedTs",
                table: "TraceabilityAttempt");

            migrationBuilder.DropIndex(
                name: "IX_TraceabilityAttempt_JobId_StartedTs",
                table: "TraceabilityAttempt");

            migrationBuilder.DropIndex(
                name: "IX_TraceabilityAttempt_Sn_StartedTs",
                table: "TraceabilityAttempt");

            migrationBuilder.DropColumn(
                name: "JobRevision",
                table: "TraceabilityRecord");

            migrationBuilder.DropColumn(
                name: "OriginalRecordId",
                table: "TraceabilityRecord");

            migrationBuilder.DropColumn(
                name: "RunKind",
                table: "TraceabilityRecord");

            migrationBuilder.DropColumn(
                name: "SampledTs",
                table: "TraceabilityRecord");

            migrationBuilder.DropColumn(
                name: "SnSource",
                table: "TraceabilityRecord");

            migrationBuilder.DropColumn(
                name: "OriginalRecordId",
                table: "TraceabilityPendingScan");

            migrationBuilder.DropColumn(
                name: "RunKind",
                table: "TraceabilityPendingScan");

            migrationBuilder.DropColumn(
                name: "AreaId",
                table: "TraceabilityAttempt");

            migrationBuilder.DropColumn(
                name: "DeviceId",
                table: "TraceabilityAttempt");

            migrationBuilder.DropColumn(
                name: "DuplicateOfRecordId",
                table: "TraceabilityAttempt");

            migrationBuilder.DropColumn(
                name: "FailureKind",
                table: "TraceabilityAttempt");

            migrationBuilder.DropColumn(
                name: "JobName",
                table: "TraceabilityAttempt");

            migrationBuilder.DropColumn(
                name: "Sn",
                table: "TraceabilityAttempt");

            migrationBuilder.DropColumn(
                name: "WindowDays",
                table: "TraceabilityAttempt");
        }
    }
}
