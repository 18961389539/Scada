using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddCalcJobSnapshotQuality : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "HoldSec",
                table: "CalcJobSnapshots",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "SkipSec",
                table: "CalcJobSnapshots",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "ZeroSec",
                table: "CalcJobSnapshots",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "HoldSec",
                table: "CalcJobSnapshots");

            migrationBuilder.DropColumn(
                name: "SkipSec",
                table: "CalcJobSnapshots");

            migrationBuilder.DropColumn(
                name: "ZeroSec",
                table: "CalcJobSnapshots");
        }
    }
}
