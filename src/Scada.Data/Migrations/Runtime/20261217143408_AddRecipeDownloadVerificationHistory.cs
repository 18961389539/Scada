using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddRecipeDownloadVerificationHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "VerifyResolvedTs",
                table: "RecipeDownloads",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "RecipeDownloadVerifications",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RecipeDownloadId = table.Column<int>(type: "INTEGER", nullable: false),
                    Ts = table.Column<long>(type: "INTEGER", nullable: false),
                    UserId = table.Column<int>(type: "INTEGER", nullable: true),
                    UserName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Result = table.Column<int>(type: "INTEGER", nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecipeDownloadVerifications", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RecipeDownloadVerifications_RecipeDownloadId_Ts",
                table: "RecipeDownloadVerifications",
                columns: new[] { "RecipeDownloadId", "Ts" });

            // 旧版单字段核对结果迁入追加表；已解决的历史记录同步关闭，未解决记录保持开启。
            migrationBuilder.Sql("""
                INSERT INTO "RecipeDownloadVerifications" ("RecipeDownloadId", "Ts", "UserId", "UserName", "Result", "Note")
                SELECT "Id", "VerifiedTs", "VerifiedByUserId", COALESCE("VerifiedBy", ''), "VerifyResult", "VerifyNote"
                FROM "RecipeDownloads"
                WHERE "VerifiedTs" IS NOT NULL;
                """);
            migrationBuilder.Sql("""
                UPDATE "RecipeDownloads"
                SET "VerifyResolvedTs" = "VerifiedTs"
                WHERE "VerifiedTs" IS NOT NULL AND "VerifyResult" IN (1, 2);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RecipeDownloadVerifications");

            migrationBuilder.DropColumn(
                name: "VerifyResolvedTs",
                table: "RecipeDownloads");
        }
    }
}
