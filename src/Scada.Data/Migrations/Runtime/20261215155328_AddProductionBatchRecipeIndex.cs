using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddProductionBatchRecipeIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_ProductionBatches_RecipeId_RecipeVersion",
                table: "ProductionBatches",
                columns: new[] { "RecipeId", "RecipeVersion" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ProductionBatches_RecipeId_RecipeVersion",
                table: "ProductionBatches");
        }
    }
}
