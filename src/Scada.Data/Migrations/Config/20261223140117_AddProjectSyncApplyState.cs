using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddProjectSyncApplyState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AppliedBy",
                table: "SyncReceipt",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AppliedSha256",
                table: "SyncReceipt",
                type: "TEXT",
                maxLength: 128,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<long>(
                name: "AppliedTs",
                table: "SyncReceipt",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ApplyAttempts",
                table: "SyncReceipt",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "PendingBaselineId",
                table: "SiteSyncState",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PendingBaselineSha256",
                table: "SiteSyncState",
                type: "TEXT",
                maxLength: 128,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "PendingBaselineVersion",
                table: "SiteSyncState",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PendingReceiptId",
                table: "SiteSyncState",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "PendingSinceTs",
                table: "SiteSyncState",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PendingTargetSha256",
                table: "SiteSyncState",
                type: "TEXT",
                maxLength: 128,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "PublishState",
                table: "SiteSyncState",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "idle");

            migrationBuilder.AddColumn<string>(
                name: "AppliedBy",
                table: "ProjectSyncPlan",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "AppliedTs",
                table: "ProjectSyncPlan",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LockedFieldsJson",
                table: "ProjectSyncPlan",
                type: "TEXT",
                nullable: false,
                defaultValue: "[]");

            // 旧版本“生成升级包即推进基线”的历史回执/计划：已应用基线已写入站点，
            // 迁移为 applied，保持历史账目与站点 AppliedBaseline* 一致。
            migrationBuilder.Sql(
                "UPDATE SyncReceipt SET Status = 'applied', AppliedTs = PublishedTs, AppliedBy = PublishedBy, " +
                "AppliedSha256 = TargetSha256, ApplyAttempts = 1 WHERE Status = 'published';");
            migrationBuilder.Sql(
                "UPDATE ProjectSyncPlan SET Status = 'applied', AppliedTs = PublishedTs, AppliedBy = PublishedBy " +
                "WHERE Status = 'published';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AppliedBy",
                table: "SyncReceipt");

            migrationBuilder.DropColumn(
                name: "AppliedSha256",
                table: "SyncReceipt");

            migrationBuilder.DropColumn(
                name: "AppliedTs",
                table: "SyncReceipt");

            migrationBuilder.DropColumn(
                name: "ApplyAttempts",
                table: "SyncReceipt");

            migrationBuilder.DropColumn(
                name: "PendingBaselineId",
                table: "SiteSyncState");

            migrationBuilder.DropColumn(
                name: "PendingBaselineSha256",
                table: "SiteSyncState");

            migrationBuilder.DropColumn(
                name: "PendingBaselineVersion",
                table: "SiteSyncState");

            migrationBuilder.DropColumn(
                name: "PendingReceiptId",
                table: "SiteSyncState");

            migrationBuilder.DropColumn(
                name: "PendingSinceTs",
                table: "SiteSyncState");

            migrationBuilder.DropColumn(
                name: "PendingTargetSha256",
                table: "SiteSyncState");

            migrationBuilder.DropColumn(
                name: "PublishState",
                table: "SiteSyncState");

            migrationBuilder.DropColumn(
                name: "AppliedBy",
                table: "ProjectSyncPlan");

            migrationBuilder.DropColumn(
                name: "AppliedTs",
                table: "ProjectSyncPlan");

            migrationBuilder.DropColumn(
                name: "LockedFieldsJson",
                table: "ProjectSyncPlan");
        }
    }
}
