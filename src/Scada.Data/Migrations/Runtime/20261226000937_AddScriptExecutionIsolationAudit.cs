using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddScriptExecutionIsolationAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ApprovalStatus",
                table: "CalcJobExecutions",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "InputDigest",
                table: "CalcJobExecutions",
                type: "TEXT",
                maxLength: 128,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "OutputDigest",
                table: "CalcJobExecutions",
                type: "TEXT",
                maxLength: 128,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ScriptHash",
                table: "CalcJobExecutions",
                type: "TEXT",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "SignatureVerified",
                table: "CalcJobExecutions",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ApprovalStatus",
                table: "CalcJobExecutions");

            migrationBuilder.DropColumn(
                name: "InputDigest",
                table: "CalcJobExecutions");

            migrationBuilder.DropColumn(
                name: "OutputDigest",
                table: "CalcJobExecutions");

            migrationBuilder.DropColumn(
                name: "ScriptHash",
                table: "CalcJobExecutions");

            migrationBuilder.DropColumn(
                name: "SignatureVerified",
                table: "CalcJobExecutions");
        }
    }
}
