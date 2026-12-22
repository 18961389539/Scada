using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddControlAuditRecovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "EventPhase",
                table: "OperationLog",
                type: "TEXT",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_OperationLog_CommandId_EventPhase",
                table: "OperationLog",
                columns: new[] { "CommandId", "EventPhase" },
                unique: true,
                filter: "\"CommandId\" IS NOT NULL AND \"EventPhase\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OperationLog_CommandId_EventPhase",
                table: "OperationLog");

            migrationBuilder.DropColumn(
                name: "EventPhase",
                table: "OperationLog");
        }
    }
}
