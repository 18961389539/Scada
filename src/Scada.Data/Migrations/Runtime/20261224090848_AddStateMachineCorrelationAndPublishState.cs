using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddStateMachineCorrelationAndPublishState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CorrelationId",
                table: "OperationLog",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CorrelationId",
                table: "LocalControlCommand",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ErrorCode",
                table: "LocalControlCommand",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CorrelationId",
                table: "GatewayCommand",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ErrorCode",
                table: "GatewayCommand",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CorrelationId",
                table: "DeviceStateTransitions",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CorrelationId",
                table: "ControlSequenceRuns",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ErrorCode",
                table: "ControlSequenceRuns",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CorrelationId",
                table: "ControlRequests",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ErrorCode",
                table: "ControlRequests",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CorrelationId",
                table: "CalcJobStates",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ErrorCode",
                table: "CalcJobStates",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastTerminationReason",
                table: "CalcJobStates",
                type: "TEXT",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TaskState",
                table: "CalcJobStates",
                type: "TEXT",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CorrelationId",
                table: "CalcJobExecutions",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ErrorCode",
                table: "CalcJobExecutions",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CorrelationId",
                table: "AlarmActivity",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_OperationLog_CorrelationId",
                table: "OperationLog",
                column: "CorrelationId");

            migrationBuilder.CreateIndex(
                name: "IX_LocalControlCommand_CorrelationId",
                table: "LocalControlCommand",
                column: "CorrelationId");

            migrationBuilder.CreateIndex(
                name: "IX_GatewayCommand_CorrelationId",
                table: "GatewayCommand",
                column: "CorrelationId");

            migrationBuilder.CreateIndex(
                name: "IX_DeviceStateTransitions_CorrelationId",
                table: "DeviceStateTransitions",
                column: "CorrelationId");

            migrationBuilder.CreateIndex(
                name: "IX_ControlSequenceRuns_CorrelationId",
                table: "ControlSequenceRuns",
                column: "CorrelationId");

            migrationBuilder.CreateIndex(
                name: "IX_ControlRequests_CorrelationId",
                table: "ControlRequests",
                column: "CorrelationId");

            migrationBuilder.CreateIndex(
                name: "IX_CalcJobExecutions_CorrelationId",
                table: "CalcJobExecutions",
                column: "CorrelationId");

            migrationBuilder.CreateIndex(
                name: "IX_AlarmActivity_CorrelationId",
                table: "AlarmActivity",
                column: "CorrelationId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OperationLog_CorrelationId",
                table: "OperationLog");

            migrationBuilder.DropIndex(
                name: "IX_LocalControlCommand_CorrelationId",
                table: "LocalControlCommand");

            migrationBuilder.DropIndex(
                name: "IX_GatewayCommand_CorrelationId",
                table: "GatewayCommand");

            migrationBuilder.DropIndex(
                name: "IX_DeviceStateTransitions_CorrelationId",
                table: "DeviceStateTransitions");

            migrationBuilder.DropIndex(
                name: "IX_ControlSequenceRuns_CorrelationId",
                table: "ControlSequenceRuns");

            migrationBuilder.DropIndex(
                name: "IX_ControlRequests_CorrelationId",
                table: "ControlRequests");

            migrationBuilder.DropIndex(
                name: "IX_CalcJobExecutions_CorrelationId",
                table: "CalcJobExecutions");

            migrationBuilder.DropIndex(
                name: "IX_AlarmActivity_CorrelationId",
                table: "AlarmActivity");

            migrationBuilder.DropColumn(
                name: "CorrelationId",
                table: "OperationLog");

            migrationBuilder.DropColumn(
                name: "CorrelationId",
                table: "LocalControlCommand");

            migrationBuilder.DropColumn(
                name: "ErrorCode",
                table: "LocalControlCommand");

            migrationBuilder.DropColumn(
                name: "CorrelationId",
                table: "GatewayCommand");

            migrationBuilder.DropColumn(
                name: "ErrorCode",
                table: "GatewayCommand");

            migrationBuilder.DropColumn(
                name: "CorrelationId",
                table: "DeviceStateTransitions");

            migrationBuilder.DropColumn(
                name: "CorrelationId",
                table: "ControlSequenceRuns");

            migrationBuilder.DropColumn(
                name: "ErrorCode",
                table: "ControlSequenceRuns");

            migrationBuilder.DropColumn(
                name: "CorrelationId",
                table: "ControlRequests");

            migrationBuilder.DropColumn(
                name: "ErrorCode",
                table: "ControlRequests");

            migrationBuilder.DropColumn(
                name: "CorrelationId",
                table: "CalcJobStates");

            migrationBuilder.DropColumn(
                name: "ErrorCode",
                table: "CalcJobStates");

            migrationBuilder.DropColumn(
                name: "LastTerminationReason",
                table: "CalcJobStates");

            migrationBuilder.DropColumn(
                name: "TaskState",
                table: "CalcJobStates");

            migrationBuilder.DropColumn(
                name: "CorrelationId",
                table: "CalcJobExecutions");

            migrationBuilder.DropColumn(
                name: "ErrorCode",
                table: "CalcJobExecutions");

            migrationBuilder.DropColumn(
                name: "CorrelationId",
                table: "AlarmActivity");
        }
    }
}
