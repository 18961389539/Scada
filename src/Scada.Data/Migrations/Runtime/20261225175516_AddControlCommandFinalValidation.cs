using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddControlCommandFinalValidation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "ExecutedAt",
                table: "LocalControlCommand",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExpectedDeviceState",
                table: "LocalControlCommand",
                type: "TEXT",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ExpireAt",
                table: "LocalControlCommand",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "IdempotencyKey",
                table: "LocalControlCommand",
                type: "TEXT",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InterlockSnapshot",
                table: "LocalControlCommand",
                type: "TEXT",
                maxLength: 8000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResultCode",
                table: "LocalControlCommand",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ExecutedAt",
                table: "GatewayCommand",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExpectedDeviceState",
                table: "GatewayCommand",
                type: "TEXT",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "IdempotencyKey",
                table: "GatewayCommand",
                type: "TEXT",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InterlockSnapshot",
                table: "GatewayCommand",
                type: "TEXT",
                maxLength: 8000,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "RequestedAt",
                table: "GatewayCommand",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "ResultCode",
                table: "GatewayCommand",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ControlCommand",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    IdempotencyScope = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    UserId = table.Column<int>(type: "INTEGER", nullable: true),
                    UserName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    DeviceId = table.Column<int>(type: "INTEGER", nullable: false),
                    TagId = table.Column<int>(type: "INTEGER", nullable: false),
                    PayloadType = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    RequestedValue = table.Column<double>(type: "REAL", nullable: false),
                    RequestedText = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    RequestedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    ExpireAt = table.Column<long>(type: "INTEGER", nullable: false),
                    ExpectedDeviceState = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    InterlockSnapshot = table.Column<string>(type: "TEXT", maxLength: 8000, nullable: true),
                    Status = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    ExecutedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    CompletedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    ResultCode = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    ResultMessage = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    ResultJson = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    CorrelationId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    ExecutionSlot = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ControlCommand", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LocalControlCommand_UserId_IdempotencyKey",
                table: "LocalControlCommand",
                columns: new[] { "UserId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GatewayCommand_UserId_IdempotencyKey",
                table: "GatewayCommand",
                columns: new[] { "UserId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ControlCommand_CorrelationId",
                table: "ControlCommand",
                column: "CorrelationId");

            migrationBuilder.CreateIndex(
                name: "IX_ControlCommand_DeviceId_Status",
                table: "ControlCommand",
                columns: new[] { "DeviceId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ControlCommand_ExecutionSlot",
                table: "ControlCommand",
                column: "ExecutionSlot",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ControlCommand_IdempotencyScope_IdempotencyKey",
                table: "ControlCommand",
                columns: new[] { "IdempotencyScope", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ControlCommand_RequestedAt",
                table: "ControlCommand",
                column: "RequestedAt");

            migrationBuilder.CreateIndex(
                name: "IX_ControlCommand_TagId_Status",
                table: "ControlCommand",
                columns: new[] { "TagId", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ControlCommand");

            migrationBuilder.DropIndex(
                name: "IX_LocalControlCommand_UserId_IdempotencyKey",
                table: "LocalControlCommand");

            migrationBuilder.DropIndex(
                name: "IX_GatewayCommand_UserId_IdempotencyKey",
                table: "GatewayCommand");

            migrationBuilder.DropColumn(
                name: "ExecutedAt",
                table: "LocalControlCommand");

            migrationBuilder.DropColumn(
                name: "ExpectedDeviceState",
                table: "LocalControlCommand");

            migrationBuilder.DropColumn(
                name: "ExpireAt",
                table: "LocalControlCommand");

            migrationBuilder.DropColumn(
                name: "IdempotencyKey",
                table: "LocalControlCommand");

            migrationBuilder.DropColumn(
                name: "InterlockSnapshot",
                table: "LocalControlCommand");

            migrationBuilder.DropColumn(
                name: "ResultCode",
                table: "LocalControlCommand");

            migrationBuilder.DropColumn(
                name: "ExecutedAt",
                table: "GatewayCommand");

            migrationBuilder.DropColumn(
                name: "ExpectedDeviceState",
                table: "GatewayCommand");

            migrationBuilder.DropColumn(
                name: "IdempotencyKey",
                table: "GatewayCommand");

            migrationBuilder.DropColumn(
                name: "InterlockSnapshot",
                table: "GatewayCommand");

            migrationBuilder.DropColumn(
                name: "RequestedAt",
                table: "GatewayCommand");

            migrationBuilder.DropColumn(
                name: "ResultCode",
                table: "GatewayCommand");
        }
    }
}
