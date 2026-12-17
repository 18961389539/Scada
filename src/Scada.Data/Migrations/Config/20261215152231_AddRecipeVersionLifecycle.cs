using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddRecipeVersionLifecycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ParametersJson",
                table: "RecipeVersions",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "PublishedBy",
                table: "RecipeVersions",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "PublishedTs",
                table: "RecipeVersions",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RetiredBy",
                table: "RecipeVersions",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "RetiredTs",
                table: "RecipeVersions",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Status",
                table: "RecipeVersions",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "TemplateRevision",
                table: "RecipeVersions",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<int>(
                name: "PublishedVersion",
                table: "Recipes",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_RecipeVersions_RecipeId_Status",
                table: "RecipeVersions",
                columns: new[] { "RecipeId", "Status" });

            migrationBuilder.Sql("""
                UPDATE "RecipeVersions"
                SET "ParametersJson" = COALESCE((
                    SELECT t."ParametersJson" FROM "RecipeTemplates" t
                    INNER JOIN "Recipes" r ON r."TemplateId" = t."Id"
                    WHERE r."Id" = "RecipeVersions"."RecipeId"
                ), '[]');
                UPDATE "RecipeVersions"
                SET "TemplateRevision" = COALESCE((
                    SELECT t."Revision" FROM "RecipeTemplates" t
                    INNER JOIN "Recipes" r ON r."TemplateId" = t."Id"
                    WHERE r."Id" = "RecipeVersions"."RecipeId"
                ), 0);
                UPDATE "RecipeVersions" SET "Status" = 1;
                UPDATE "RecipeVersions"
                SET "Status" = 2
                WHERE "Version" <> (SELECT r."CurrentVersion" FROM "Recipes" r WHERE r."Id" = "RecipeVersions"."RecipeId");
                UPDATE "Recipes" SET "PublishedVersion" = CASE WHEN "CurrentVersion" > 0 THEN "CurrentVersion" ELSE NULL END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_RecipeVersions_RecipeId_Status",
                table: "RecipeVersions");

            migrationBuilder.DropColumn(
                name: "ParametersJson",
                table: "RecipeVersions");

            migrationBuilder.DropColumn(
                name: "PublishedBy",
                table: "RecipeVersions");

            migrationBuilder.DropColumn(
                name: "PublishedTs",
                table: "RecipeVersions");

            migrationBuilder.DropColumn(
                name: "RetiredBy",
                table: "RecipeVersions");

            migrationBuilder.DropColumn(
                name: "RetiredTs",
                table: "RecipeVersions");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "RecipeVersions");

            migrationBuilder.DropColumn(
                name: "TemplateRevision",
                table: "RecipeVersions");

            migrationBuilder.DropColumn(
                name: "PublishedVersion",
                table: "Recipes");
        }
    }
}
