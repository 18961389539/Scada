using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddTraceabilityCycleTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CycleNo",
                table: "TraceabilityScanEvent",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CycleNo",
                table: "TraceabilityRecord",
                type: "TEXT",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "NormalizedSn",
                table: "TraceabilityRecord",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "RawSn",
                table: "TraceabilityRecord",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SnPath",
                table: "TraceabilityRecord",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "CycleNo",
                table: "TraceabilityPendingScan",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RawSn",
                table: "TraceabilityPendingScan",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "CycleNo",
                table: "TraceabilityManualRecord",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NormalizedSn",
                table: "TraceabilityManualRecord",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "RawSn",
                table: "TraceabilityManualRecord",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "CycleNo",
                table: "TraceabilityAttempt",
                type: "TEXT",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "Kind",
                table: "TraceabilityAttempt",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "NormalizedSn",
                table: "TraceabilityAttempt",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "RawSn",
                table: "TraceabilityAttempt",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Reason",
                table: "TraceabilityAttempt",
                type: "TEXT",
                maxLength: 500,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<long>(
                name: "RecordId",
                table: "TraceabilityAttempt",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RetryCount",
                table: "TraceabilityAttempt",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "RetryOfAttemptId",
                table: "TraceabilityAttempt",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "RetryOfRecordId",
                table: "TraceabilityAttempt",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SnPath",
                table: "TraceabilityAttempt",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityRecord_JobId_CycleNo",
                table: "TraceabilityRecord",
                columns: new[] { "JobId", "CycleNo" });

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityAttempt_JobId_CycleNo_StartedTs",
                table: "TraceabilityAttempt",
                columns: new[] { "JobId", "CycleNo", "StartedTs" });

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityAttempt_RecordId",
                table: "TraceabilityAttempt",
                column: "RecordId");

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityAttempt_RetryOfRecordId",
                table: "TraceabilityAttempt",
                column: "RetryOfRecordId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_TraceabilityRecord_JobId_CycleNo",
                table: "TraceabilityRecord");

            migrationBuilder.DropIndex(
                name: "IX_TraceabilityAttempt_JobId_CycleNo_StartedTs",
                table: "TraceabilityAttempt");

            migrationBuilder.DropIndex(
                name: "IX_TraceabilityAttempt_RecordId",
                table: "TraceabilityAttempt");

            migrationBuilder.DropIndex(
                name: "IX_TraceabilityAttempt_RetryOfRecordId",
                table: "TraceabilityAttempt");

            migrationBuilder.DropColumn(
                name: "CycleNo",
                table: "TraceabilityScanEvent");

            migrationBuilder.DropColumn(
                name: "CycleNo",
                table: "TraceabilityRecord");

            migrationBuilder.DropColumn(
                name: "NormalizedSn",
                table: "TraceabilityRecord");

            migrationBuilder.DropColumn(
                name: "RawSn",
                table: "TraceabilityRecord");

            migrationBuilder.DropColumn(
                name: "SnPath",
                table: "TraceabilityRecord");

            migrationBuilder.DropColumn(
                name: "CycleNo",
                table: "TraceabilityPendingScan");

            migrationBuilder.DropColumn(
                name: "RawSn",
                table: "TraceabilityPendingScan");

            migrationBuilder.DropColumn(
                name: "CycleNo",
                table: "TraceabilityManualRecord");

            migrationBuilder.DropColumn(
                name: "NormalizedSn",
                table: "TraceabilityManualRecord");

            migrationBuilder.DropColumn(
                name: "RawSn",
                table: "TraceabilityManualRecord");

            migrationBuilder.DropColumn(
                name: "CycleNo",
                table: "TraceabilityAttempt");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "TraceabilityAttempt");

            migrationBuilder.DropColumn(
                name: "NormalizedSn",
                table: "TraceabilityAttempt");

            migrationBuilder.DropColumn(
                name: "RawSn",
                table: "TraceabilityAttempt");

            migrationBuilder.DropColumn(
                name: "Reason",
                table: "TraceabilityAttempt");

            migrationBuilder.DropColumn(
                name: "RecordId",
                table: "TraceabilityAttempt");

            migrationBuilder.DropColumn(
                name: "RetryCount",
                table: "TraceabilityAttempt");

            migrationBuilder.DropColumn(
                name: "RetryOfAttemptId",
                table: "TraceabilityAttempt");

            migrationBuilder.DropColumn(
                name: "RetryOfRecordId",
                table: "TraceabilityAttempt");

            migrationBuilder.DropColumn(
                name: "SnPath",
                table: "TraceabilityAttempt");
        }
    }
}
