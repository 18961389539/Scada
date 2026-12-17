using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddRecipeDownloadVerification : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "VerifiedBy",
                table: "RecipeDownloads",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "VerifiedByUserId",
                table: "RecipeDownloads",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "VerifiedTs",
                table: "RecipeDownloads",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "VerifyNote",
                table: "RecipeDownloads",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "VerifyResult",
                table: "RecipeDownloads",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "VerifiedBy",
                table: "RecipeDownloads");

            migrationBuilder.DropColumn(
                name: "VerifiedByUserId",
                table: "RecipeDownloads");

            migrationBuilder.DropColumn(
                name: "VerifiedTs",
                table: "RecipeDownloads");

            migrationBuilder.DropColumn(
                name: "VerifyNote",
                table: "RecipeDownloads");

            migrationBuilder.DropColumn(
                name: "VerifyResult",
                table: "RecipeDownloads");
        }
    }
}
