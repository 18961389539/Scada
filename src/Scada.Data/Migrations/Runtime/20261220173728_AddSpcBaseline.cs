using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddSpcBaseline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SpcBaseline",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ChartId = table.Column<int>(type: "INTEGER", nullable: false),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false),
                    ProductId = table.Column<int>(type: "INTEGER", nullable: true),
                    DeviceId = table.Column<int>(type: "INTEGER", nullable: true),
                    ProcessVersion = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    EstablishedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    SubgroupCount = table.Column<int>(type: "INTEGER", nullable: false),
                    CenterLine = table.Column<double>(type: "REAL", nullable: false),
                    UpperControlLimit = table.Column<double>(type: "REAL", nullable: false),
                    LowerControlLimit = table.Column<double>(type: "REAL", nullable: false),
                    RangeCenter = table.Column<double>(type: "REAL", nullable: true),
                    RangeUpperControlLimit = table.Column<double>(type: "REAL", nullable: true),
                    RangeLowerControlLimit = table.Column<double>(type: "REAL", nullable: true),
                    SigmaWithin = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SpcBaseline", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SpcBaseline_ChartId_ProductId_DeviceId_ProcessVersion",
                table: "SpcBaseline",
                columns: new[] { "ChartId", "ProductId", "DeviceId", "ProcessVersion" });

            migrationBuilder.CreateIndex(
                name: "IX_SpcBaseline_ChartId_Revision",
                table: "SpcBaseline",
                columns: new[] { "ChartId", "Revision" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SpcBaseline");
        }
    }
}
