using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Config
{
    /// <inheritdoc />
    public partial class AddQualityStandards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "QualityStandard",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ProductId = table.Column<int>(type: "INTEGER", nullable: false),
                    ProcessUnitId = table.Column<int>(type: "INTEGER", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    EffectiveFrom = table.Column<long>(type: "INTEGER", nullable: true),
                    EffectiveTo = table.Column<long>(type: "INTEGER", nullable: true),
                    Description = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, defaultValue: ""),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: "")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QualityStandard", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QualityStandard_ProcessUnit_ProcessUnitId",
                        column: x => x.ProcessUnitId,
                        principalTable: "ProcessUnit",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_QualityStandard_ProductionProduct_ProductId",
                        column: x => x.ProductId,
                        principalTable: "ProductionProduct",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "QualityStandardItem",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    StandardId = table.Column<int>(type: "INTEGER", nullable: false),
                    Seq = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Unit = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false, defaultValue: ""),
                    Nominal = table.Column<double>(type: "REAL", nullable: true),
                    LowerTolerance = table.Column<double>(type: "REAL", nullable: true),
                    UpperTolerance = table.Column<double>(type: "REAL", nullable: true),
                    Required = table.Column<bool>(type: "INTEGER", nullable: false),
                    Method = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false, defaultValue: ""),
                    TagId = table.Column<int>(type: "INTEGER", nullable: true),
                    Description = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false, defaultValue: "")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QualityStandardItem", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QualityStandardItem_QualityStandard_StandardId",
                        column: x => x.StandardId,
                        principalTable: "QualityStandard",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_QualityStandard_ProcessUnitId",
                table: "QualityStandard",
                column: "ProcessUnitId");

            migrationBuilder.CreateIndex(
                name: "IX_QualityStandard_ProductId_ProcessUnitId_Status",
                table: "QualityStandard",
                columns: new[] { "ProductId", "ProcessUnitId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_QualityStandard_ProductId_ProcessUnitId_Version",
                table: "QualityStandard",
                columns: new[] { "ProductId", "ProcessUnitId", "Version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_QualityStandardItem_StandardId_Seq",
                table: "QualityStandardItem",
                columns: new[] { "StandardId", "Seq" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "QualityStandardItem");

            migrationBuilder.DropTable(
                name: "QualityStandard");
        }
    }
}
