using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddProcessUnits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "UnitId",
                table: "RecipeTemplates",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "UnitId",
                table: "ControlSequences",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ProcessUnit",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    EquipmentModulesJson = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProcessUnit", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProcessUnit_Area_AreaId",
                        column: x => x.AreaId,
                        principalTable: "Area",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RecipeTemplates_UnitId",
                table: "RecipeTemplates",
                column: "UnitId");

            migrationBuilder.CreateIndex(
                name: "IX_ControlSequences_UnitId",
                table: "ControlSequences",
                column: "UnitId");

            migrationBuilder.CreateIndex(
                name: "IX_ProcessUnit_AreaId_Name",
                table: "ProcessUnit",
                columns: new[] { "AreaId", "Name" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_ControlSequences_ProcessUnit_UnitId",
                table: "ControlSequences",
                column: "UnitId",
                principalTable: "ProcessUnit",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_RecipeTemplates_ProcessUnit_UnitId",
                table: "RecipeTemplates",
                column: "UnitId",
                principalTable: "ProcessUnit",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ControlSequences_ProcessUnit_UnitId",
                table: "ControlSequences");

            migrationBuilder.DropForeignKey(
                name: "FK_RecipeTemplates_ProcessUnit_UnitId",
                table: "RecipeTemplates");

            migrationBuilder.DropTable(
                name: "ProcessUnit");

            migrationBuilder.DropIndex(
                name: "IX_RecipeTemplates_UnitId",
                table: "RecipeTemplates");

            migrationBuilder.DropIndex(
                name: "IX_ControlSequences_UnitId",
                table: "ControlSequences");

            migrationBuilder.DropColumn(
                name: "UnitId",
                table: "RecipeTemplates");

            migrationBuilder.DropColumn(
                name: "UnitId",
                table: "ControlSequences");
        }
    }
}
