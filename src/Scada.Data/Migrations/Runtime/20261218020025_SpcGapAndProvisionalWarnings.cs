using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class SpcGapAndProvisionalWarnings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "GapBefore",
                table: "SpcSample",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "LimitsProvisional",
                table: "SpcSample",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "RangeValid",
                table: "SpcSample",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsProvisional",
                table: "SpcViolation",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "GapBefore",
                table: "SpcSample");

            migrationBuilder.DropColumn(
                name: "LimitsProvisional",
                table: "SpcSample");

            migrationBuilder.DropColumn(
                name: "RangeValid",
                table: "SpcSample");

            migrationBuilder.DropColumn(
                name: "IsProvisional",
                table: "SpcViolation");
        }
    }
}
