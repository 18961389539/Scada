using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddProjectPublishState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PublishCorrelationId",
                table: "ConfigVersions",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PublishErrorCode",
                table: "ConfigVersions",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PublishState",
                table: "ConfigVersions",
                type: "TEXT",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "PublishUpdatedTs",
                table: "ConfigVersions",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PublishCorrelationId",
                table: "ConfigVersions");

            migrationBuilder.DropColumn(
                name: "PublishErrorCode",
                table: "ConfigVersions");

            migrationBuilder.DropColumn(
                name: "PublishState",
                table: "ConfigVersions");

            migrationBuilder.DropColumn(
                name: "PublishUpdatedTs",
                table: "ConfigVersions");
        }
    }
}
