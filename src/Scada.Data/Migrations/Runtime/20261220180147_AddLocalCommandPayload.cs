using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddLocalCommandPayload : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ContentHash",
                table: "LocalControlCommand",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PayloadType",
                table: "LocalControlCommand",
                type: "TEXT",
                maxLength: 16,
                nullable: false,
                defaultValue: "Number");

            migrationBuilder.AddColumn<string>(
                name: "Text",
                table: "LocalControlCommand",
                type: "TEXT",
                maxLength: 4000,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ContentHash",
                table: "LocalControlCommand");

            migrationBuilder.DropColumn(
                name: "PayloadType",
                table: "LocalControlCommand");

            migrationBuilder.DropColumn(
                name: "Text",
                table: "LocalControlCommand");
        }
    }
}
