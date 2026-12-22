using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddTraceabilityMaterialLots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TraceabilityMaterialLot",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false),
                    LotNo = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    MaterialCode = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    MaterialName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false, defaultValue: ""),
                    Supplier = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false, defaultValue: ""),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TraceabilityMaterialLot", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TraceabilityMaterialBinding",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    LotId = table.Column<int>(type: "INTEGER", nullable: false),
                    Sn = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    AreaId = table.Column<int>(type: "INTEGER", nullable: false),
                    JobId = table.Column<int>(type: "INTEGER", nullable: true),
                    JobName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    Quantity = table.Column<double>(type: "REAL", nullable: true),
                    Unit = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false, defaultValue: ""),
                    Operator = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    Source = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false, defaultValue: "Manual"),
                    Note = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false, defaultValue: ""),
                    BoundTs = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: ""),
                    CreatedTs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TraceabilityMaterialBinding", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityMaterialLot_AreaId",
                table: "TraceabilityMaterialLot",
                column: "AreaId");

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityMaterialLot_LotNo",
                table: "TraceabilityMaterialLot",
                column: "LotNo",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityMaterialLot_UpdatedTs",
                table: "TraceabilityMaterialLot",
                column: "UpdatedTs");

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityMaterialBinding_AreaId",
                table: "TraceabilityMaterialBinding",
                column: "AreaId");

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityMaterialBinding_BoundTs",
                table: "TraceabilityMaterialBinding",
                column: "BoundTs");

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityMaterialBinding_LotId_BoundTs",
                table: "TraceabilityMaterialBinding",
                columns: new[] { "LotId", "BoundTs" });

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityMaterialBinding_LotId_Sn",
                table: "TraceabilityMaterialBinding",
                columns: new[] { "LotId", "Sn" });

            migrationBuilder.CreateIndex(
                name: "IX_TraceabilityMaterialBinding_Sn_BoundTs",
                table: "TraceabilityMaterialBinding",
                columns: new[] { "Sn", "BoundTs" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TraceabilityMaterialBinding");

            migrationBuilder.DropTable(
                name: "TraceabilityMaterialLot");
        }
    }
}