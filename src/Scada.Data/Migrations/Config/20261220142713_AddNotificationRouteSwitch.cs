using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddNotificationRouteSwitch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "StagingApplyTagId",
                table: "RecipeVersions",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StagingApplyTagId",
                table: "RecipeTemplates",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FallbackChannelId",
                table: "NotificationRoute",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ShiftSwitch",
                table: "NotificationRoute",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_NotificationRoute_FallbackChannelId",
                table: "NotificationRoute",
                column: "FallbackChannelId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_NotificationRoute_FallbackChannelId",
                table: "NotificationRoute");

            migrationBuilder.DropColumn(
                name: "StagingApplyTagId",
                table: "RecipeVersions");

            migrationBuilder.DropColumn(
                name: "StagingApplyTagId",
                table: "RecipeTemplates");

            migrationBuilder.DropColumn(
                name: "FallbackChannelId",
                table: "NotificationRoute");

            migrationBuilder.DropColumn(
                name: "ShiftSwitch",
                table: "NotificationRoute");
        }
    }
}
