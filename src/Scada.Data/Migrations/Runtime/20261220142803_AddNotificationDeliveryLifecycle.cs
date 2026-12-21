using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddNotificationDeliveryLifecycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "StagingApplyCommandId",
                table: "RecipeDownloads",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StagingApplyMessage",
                table: "RecipeDownloads",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "StagingApplyReadBack",
                table: "RecipeDownloads",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StagingApplyStatus",
                table: "RecipeDownloads",
                type: "TEXT",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StagingApplyTagId",
                table: "RecipeDownloads",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "AcceptedTs",
                table: "NotificationOutbox",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ConfirmedBy",
                table: "NotificationOutbox",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ConfirmedTs",
                table: "NotificationOutbox",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeliveryKey",
                table: "NotificationOutbox",
                type: "TEXT",
                maxLength: 160,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "MayDuplicate",
                table: "NotificationOutbox",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "OutcomeUnknown",
                table: "NotificationOutbox",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_NotificationOutbox_DeliveryKey",
                table: "NotificationOutbox",
                column: "DeliveryKey",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_NotificationOutbox_DeliveryKey",
                table: "NotificationOutbox");

            migrationBuilder.DropColumn(
                name: "StagingApplyCommandId",
                table: "RecipeDownloads");

            migrationBuilder.DropColumn(
                name: "StagingApplyMessage",
                table: "RecipeDownloads");

            migrationBuilder.DropColumn(
                name: "StagingApplyReadBack",
                table: "RecipeDownloads");

            migrationBuilder.DropColumn(
                name: "StagingApplyStatus",
                table: "RecipeDownloads");

            migrationBuilder.DropColumn(
                name: "StagingApplyTagId",
                table: "RecipeDownloads");

            migrationBuilder.DropColumn(
                name: "AcceptedTs",
                table: "NotificationOutbox");

            migrationBuilder.DropColumn(
                name: "ConfirmedBy",
                table: "NotificationOutbox");

            migrationBuilder.DropColumn(
                name: "ConfirmedTs",
                table: "NotificationOutbox");

            migrationBuilder.DropColumn(
                name: "DeliveryKey",
                table: "NotificationOutbox");

            migrationBuilder.DropColumn(
                name: "MayDuplicate",
                table: "NotificationOutbox");

            migrationBuilder.DropColumn(
                name: "OutcomeUnknown",
                table: "NotificationOutbox");
        }
    }
}
