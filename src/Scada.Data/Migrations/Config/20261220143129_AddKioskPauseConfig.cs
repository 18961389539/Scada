using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddKioskPauseConfig : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AlarmPauseLevelsJson",
                table: "KioskPlaylist",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "PauseOnAlarm",
                table: "KioskPlaylist",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AlarmPauseLevelsJson",
                table: "KioskPlaylist");

            migrationBuilder.DropColumn(
                name: "PauseOnAlarm",
                table: "KioskPlaylist");

        }
    }
}
