using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddQualityInspectionSnapshot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Instrument",
                table: "QualityInspectionItem",
                type: "TEXT",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<double>(
                name: "RawReading",
                table: "QualityInspectionItem",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Instrument",
                table: "QualityInspection",
                type: "TEXT",
                maxLength: 100,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Instrument",
                table: "QualityInspectionItem");

            migrationBuilder.DropColumn(
                name: "RawReading",
                table: "QualityInspectionItem");

            migrationBuilder.DropColumn(
                name: "Instrument",
                table: "QualityInspection");
        }
    }
}
