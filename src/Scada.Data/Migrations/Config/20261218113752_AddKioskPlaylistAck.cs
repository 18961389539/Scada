using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddKioskPlaylistAck : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AckBy",
                table: "KioskPlaylist",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "AckRevision",
                table: "KioskPlaylist",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "AckTs",
                table: "KioskPlaylist",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AckBy",
                table: "KioskPlaylist");

            migrationBuilder.DropColumn(
                name: "AckRevision",
                table: "KioskPlaylist");

            migrationBuilder.DropColumn(
                name: "AckTs",
                table: "KioskPlaylist");
        }
    }
}
