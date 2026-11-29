using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddAcquisitionActivePathId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ActivePathId",
                table: "DeviceAcquisitionStates",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_DeviceAcquisitionStates_ActivePathId",
                table: "DeviceAcquisitionStates",
                column: "ActivePathId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_DeviceAcquisitionStates_ActivePathId",
                table: "DeviceAcquisitionStates");

            migrationBuilder.DropColumn(
                name: "ActivePathId",
                table: "DeviceAcquisitionStates");
        }
    }
}
