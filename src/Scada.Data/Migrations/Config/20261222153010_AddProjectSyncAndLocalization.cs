using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddProjectSyncAndLocalization : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ProjectSyncPlan",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PlanId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SiteId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    BaselineId = table.Column<int>(type: "INTEGER", nullable: false),
                    BaselineVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    BaselineSha256 = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    PreviousBaselineId = table.Column<int>(type: "INTEGER", nullable: true),
                    PreviousBaselineVersion = table.Column<int>(type: "INTEGER", nullable: true),
                    PreviousBaselineSha256 = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    LiveSha256 = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    MergedPackageJson = table.Column<string>(type: "TEXT", nullable: false),
                    MergedSha256 = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    ChangesJson = table.Column<string>(type: "TEXT", nullable: false),
                    RisksJson = table.Column<string>(type: "TEXT", nullable: false),
                    DependenciesJson = table.Column<string>(type: "TEXT", nullable: false),
                    ErrorsJson = table.Column<string>(type: "TEXT", nullable: false),
                    WarningsJson = table.Column<string>(type: "TEXT", nullable: false),
                    SummaryJson = table.Column<string>(type: "TEXT", nullable: false),
                    RollbackBaselineId = table.Column<int>(type: "INTEGER", nullable: true),
                    RollbackBaselineVersion = table.Column<int>(type: "INTEGER", nullable: true),
                    RollbackSha256 = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    RollbackSnapshotSha256 = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    Ready = table.Column<bool>(type: "INTEGER", nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    PublishedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    PublishedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    ReceiptId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectSyncPlan", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ProjectTextResourceState",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Locale = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    ActiveVersionId = table.Column<int>(type: "INTEGER", nullable: true),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectTextResourceState", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ProjectTextResourceVersion",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Locale = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    CatalogSha256 = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    EntriesJson = table.Column<string>(type: "TEXT", nullable: false),
                    SummaryJson = table.Column<string>(type: "TEXT", nullable: false),
                    ContentSha256 = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    ReviewedTextIdsJson = table.Column<string>(type: "TEXT", nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    PublishedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    PublishedTs = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectTextResourceVersion", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SiteSyncState",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SiteId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    BaselineKey = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    AppliedBaselineId = table.Column<int>(type: "INTEGER", nullable: true),
                    AppliedBaselineVersion = table.Column<int>(type: "INTEGER", nullable: true),
                    AppliedBaselineSha256 = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    LivePackageJson = table.Column<string>(type: "TEXT", nullable: false),
                    LiveSha256 = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    LockedFieldsJson = table.Column<string>(type: "TEXT", nullable: false),
                    LastReceiptId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SiteSyncState", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SyncBaseline",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    BaselineKey = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    PackageJson = table.Column<string>(type: "TEXT", nullable: false),
                    ContentSha256 = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    SummaryJson = table.Column<string>(type: "TEXT", nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SyncBaseline", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SyncReceipt",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ReceiptId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    PlanId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SiteId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    BaselineId = table.Column<int>(type: "INTEGER", nullable: false),
                    BaselineVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    BaselineSha256 = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    TargetSha256 = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    SnapshotSha256 = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    SnapshotPackageJson = table.Column<string>(type: "TEXT", nullable: false),
                    RollbackBaselineId = table.Column<int>(type: "INTEGER", nullable: true),
                    RollbackBaselineVersion = table.Column<int>(type: "INTEGER", nullable: true),
                    RollbackSha256 = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    PackageJson = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Error = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    BaselineAdvanced = table.Column<bool>(type: "INTEGER", nullable: false),
                    PublishedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    PublishedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SyncReceipt", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProjectSyncPlan_BaselineId",
                table: "ProjectSyncPlan",
                column: "BaselineId");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectSyncPlan_PlanId",
                table: "ProjectSyncPlan",
                column: "PlanId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProjectSyncPlan_SiteId_CreatedTs",
                table: "ProjectSyncPlan",
                columns: new[] { "SiteId", "CreatedTs" });

            migrationBuilder.CreateIndex(
                name: "IX_ProjectTextResourceState_Locale",
                table: "ProjectTextResourceState",
                column: "Locale",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProjectTextResourceVersion_Locale_Version",
                table: "ProjectTextResourceVersion",
                columns: new[] { "Locale", "Version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProjectTextResourceVersion_Status",
                table: "ProjectTextResourceVersion",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_SiteSyncState_BaselineKey",
                table: "SiteSyncState",
                column: "BaselineKey");

            migrationBuilder.CreateIndex(
                name: "IX_SiteSyncState_SiteId",
                table: "SiteSyncState",
                column: "SiteId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SyncBaseline_BaselineKey_Version",
                table: "SyncBaseline",
                columns: new[] { "BaselineKey", "Version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SyncReceipt_PlanId",
                table: "SyncReceipt",
                column: "PlanId");

            migrationBuilder.CreateIndex(
                name: "IX_SyncReceipt_ReceiptId",
                table: "SyncReceipt",
                column: "ReceiptId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SyncReceipt_SiteId_PublishedTs",
                table: "SyncReceipt",
                columns: new[] { "SiteId", "PublishedTs" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProjectSyncPlan");

            migrationBuilder.DropTable(
                name: "ProjectTextResourceState");

            migrationBuilder.DropTable(
                name: "ProjectTextResourceVersion");

            migrationBuilder.DropTable(
                name: "SiteSyncState");

            migrationBuilder.DropTable(
                name: "SyncBaseline");

            migrationBuilder.DropTable(
                name: "SyncReceipt");
        }
    }
}
