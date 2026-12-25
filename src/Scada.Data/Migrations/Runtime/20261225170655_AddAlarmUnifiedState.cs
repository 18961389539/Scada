using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddAlarmUnifiedState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AckNote",
                table: "AlarmEvent",
                type: "TEXT",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CorrelationId",
                table: "AlarmEvent",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Escalated",
                table: "AlarmEvent",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "EscalatedTs",
                table: "AlarmEvent",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "EscalationCount",
                table: "AlarmEvent",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "FloodAreaId",
                table: "AlarmEvent",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MergedCount",
                table: "AlarmEvent",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "OutOfService",
                table: "AlarmEvent",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "SuppressSource",
                table: "AlarmEvent",
                type: "TEXT",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "SuppressUntilTs",
                table: "AlarmEvent",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SuppressedBy",
                table: "AlarmEvent",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "SuppressedTs",
                table: "AlarmEvent",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AckNote",
                table: "AlarmEvent");

            migrationBuilder.DropColumn(
                name: "CorrelationId",
                table: "AlarmEvent");

            migrationBuilder.DropColumn(
                name: "Escalated",
                table: "AlarmEvent");

            migrationBuilder.DropColumn(
                name: "EscalatedTs",
                table: "AlarmEvent");

            migrationBuilder.DropColumn(
                name: "EscalationCount",
                table: "AlarmEvent");

            migrationBuilder.DropColumn(
                name: "FloodAreaId",
                table: "AlarmEvent");

            migrationBuilder.DropColumn(
                name: "MergedCount",
                table: "AlarmEvent");

            migrationBuilder.DropColumn(
                name: "OutOfService",
                table: "AlarmEvent");

            migrationBuilder.DropColumn(
                name: "SuppressSource",
                table: "AlarmEvent");

            migrationBuilder.DropColumn(
                name: "SuppressUntilTs",
                table: "AlarmEvent");

            migrationBuilder.DropColumn(
                name: "SuppressedBy",
                table: "AlarmEvent");

            migrationBuilder.DropColumn(
                name: "SuppressedTs",
                table: "AlarmEvent");
        }
    }
}
