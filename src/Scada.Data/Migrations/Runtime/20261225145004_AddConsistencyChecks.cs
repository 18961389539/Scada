using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scada.Data.Migrations.Runtime
{
    /// <inheritdoc />
    public partial class AddConsistencyChecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ConsistencyChecks",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CheckKind = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Scope = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false, defaultValue: "ok"),
                    Detail = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false, defaultValue: ""),
                    CorrelationId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false, defaultValue: ""),
                    DetectedTs = table.Column<long>(type: "INTEGER", nullable: false),
                    RepairedTs = table.Column<long>(type: "INTEGER", nullable: true),
                    RepairCount = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConsistencyChecks", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ConsistencyChecks_CheckKind_Scope",
                table: "ConsistencyChecks",
                columns: new[] { "CheckKind", "Scope" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ConsistencyChecks_DetectedTs",
                table: "ConsistencyChecks",
                column: "DetectedTs");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ConsistencyChecks");
        }
    }
}
